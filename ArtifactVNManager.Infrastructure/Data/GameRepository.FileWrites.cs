using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using ArtifactVNManager.Core.Library;
using Microsoft.Data.Sqlite;

namespace ArtifactVNManager.Infrastructure.Data;

public sealed partial class GameRepository
{
    private string FileWriteDirectory => Path.Combine(paths.DataDirectory, "library-file-writes");

    public void RecoverLibraryFileWrites()
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction(deferred: false);
        RecoverLibraryFileWrites(connection, transaction);
        transaction.Commit();
    }

    private void RecoverLibraryFileWrites(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!IsManagedDirectory(FileWriteDirectory))
            return;

        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = "SELECT 1 FROM committed_library_file_writes WHERE id = $id;";
        var id = check.Parameters.Add("$id", SqliteType.Text);
        bool pending = false;
        foreach (string journal in Directory.EnumerateFiles(FileWriteDirectory, "*.journal"))
        {
            id.Value = Path.GetFileNameWithoutExtension(journal);
            bool committed = check.ExecuteScalar() is not null;
            try
            {
                RecoverJournal(journal, committed);
                File.Delete(journal);
            }
            catch (Exception error) when (committed && error is (IOException or UnauthorizedAccessException))
            {
                pending = true;
                Trace.TraceWarning($"暂时无法清理已提交的文件日志。{error.Message}");
            }
        }

        if (!pending)
        {
            check.CommandText = "DELETE FROM committed_library_file_writes;";
            check.ExecuteNonQuery();
        }
    }

    private void RecoverJournal(string journal, bool committed)
    {
        string log = File.ReadAllText(journal);
        int lastRecord = log.LastIndexOf('\n');
        if (lastRecord < 0)
            return;

        // A trailing partial record never reached the flush that precedes a file change.
        foreach (string row in log[..lastRecord].Split('\n').Reverse())
        {
            string[] entry = row.Split('\t');
            if (entry.Length is not (1 or 2))
                throw new InvalidDataException("游戏库文件恢复日志包含无效记录。");
            string path = Uri.UnescapeDataString(entry[0]);
            string? backup = entry.Length == 2 ? Uri.UnescapeDataString(entry[1]) : null;
            ValidateRecoveryPath(path);
            if (backup is not null)
                ValidateRecoveryPath(backup);

            if (committed)
            {
                if (backup is not null)
                    DeleteIfPresent(backup);
            }
            else if (backup is null)
                DeleteIfPresent(path);
            else
            {
                try
                {
                    File.Move(backup, path, overwrite: true);
                }
                catch (FileNotFoundException)
                {
                    // No backup exists if the replacement did not start or was already undone.
                }
            }
        }
    }

    private void ValidateRecoveryPath(string path)
    {
        string games = Path.GetFullPath(Path.Combine(paths.RootDirectory, "games"));
        string fullPath = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(games, fullPath);
        if (!LocalGameScanner.PathComparer.Equals(path, fullPath) || Path.IsPathRooted(relative)
            || relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || !relative.Contains(Path.DirectorySeparatorChar))
            throw new InvalidDataException("游戏库文件恢复路径超出游戏数据目录。");

        for (string? parent = Path.GetDirectoryName(fullPath); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            IsManagedDirectory(parent);
            if (LocalGameScanner.PathComparer.Equals(parent, games))
                break;
        }
    }

    private static void DeleteIfPresent(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private void DeleteUnreferencedCovers(SqliteConnection connection, SqliteTransaction transaction,
        System.Collections.Generic.IEnumerable<string> candidates)
    {
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = "SELECT cover_path FROM games WHERE id = $id;";
        var id = check.Parameters.Add("$id", SqliteType.Text);
        foreach (string path in candidates)
        {
            id.Value = Path.GetFileName(Path.GetDirectoryName(path));
            if (check.ExecuteScalar() is string stored
                && LocalGameScanner.PathComparer.Equals(ResolvePresentationPath(stored), path))
                continue;
            ValidateRecoveryPath(path);
            DeleteIfPresent(path);
        }
    }

    private sealed class LibraryFileWrite(string directory)
    {
        private readonly string _id = Guid.NewGuid().ToString("N");
        private bool _hasRecords;

        internal void AddNew(string path)
        {
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException($"游戏库文件已存在：{path}");
            Record(path, backup: null);
        }

        internal void Record(string path, string? backup)
        {
            Directory.CreateDirectory(directory);
            using var stream = new FileStream(Path.Combine(directory, _id + ".journal"), FileMode.Append, FileAccess.Write);
            string entry = Uri.EscapeDataString(Path.GetFullPath(path));
            if (backup is not null)
                entry += "\t" + Uri.EscapeDataString(Path.GetFullPath(backup));
            stream.Write(Encoding.UTF8.GetBytes(entry + "\n"));
            stream.Flush(flushToDisk: true);
            _hasRecords = true;
        }

        internal void MarkCommitted(SqliteConnection connection, SqliteTransaction transaction)
        {
            if (!_hasRecords)
                return;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO committed_library_file_writes (id) VALUES ($id);";
            command.Parameters.AddWithValue("$id", _id);
            command.ExecuteNonQuery();
        }
    }
}
