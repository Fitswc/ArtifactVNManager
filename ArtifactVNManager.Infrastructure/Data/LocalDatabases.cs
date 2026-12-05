using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if DEBUG
using System.Diagnostics;
#endif
using System.Text.Json;
using System.Threading;
using ArtifactVNManager.Core.Library;
using Microsoft.Data.Sqlite;

namespace ArtifactVNManager.Infrastructure.Data;

public sealed class LocalDatabases(AppDataPaths paths)
{
    public AppDataPaths Paths => paths;

    public void InitializeLibrary() => Initialize(paths.LibraryDatabase, "library.sql", schemaVersion: 4);

    public void InitializeTelemetry() => Initialize(paths.TelemetryDatabase, "telemetry-v1.sql", schemaVersion: 1);

    public IReadOnlyList<LibraryGame> ReadLibraryGames(CancellationToken cancellationToken)
    {
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = paths.LibraryDatabase,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        using var connection = new SqliteConnection(settings.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        // 下方按列序号读取结果。修改 read-library-games.sql 的投影时须同步这些序号。
        command.CommandText = ReadSql("read-library-games.sql");
        using var reader = command.ExecuteReader();
        var games = new List<LibraryGame>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var tags = JsonDocument.Parse(reader.GetString(14));
            string? directory = Text(9);
            string? executable = Text(10);
            games.Add(new LibraryGame(
                reader.GetString(0),
                reader.GetString(1),
                Text(2),
                Text(3),
                Text(4),
                Text(5),
                reader.IsDBNull(6) ? null : reader.GetDouble(6),
                ResolveArtworkPath(Text(7)),
                ResolveArtworkPath(Text(8)),
                directory,
                executable,
                Text(11),
                LocalGameExecutable.CurrentStatus(directory, executable),
                reader.GetInt64(13),
                GameTags.Combine(tags.RootElement.EnumerateArray().Select(tag => tag.GetString())),
                reader.GetString(15),
                Text(12),
                Text(16), Text(17),
                Text(18)));
        }
        return games;

        string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    public string? ResolveArtworkPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            var absolute = Path.GetFullPath(path, paths.RootDirectory);
            if (Path.IsPathFullyQualified(path))
                return absolute;

            var relative = Path.GetRelativePath(paths.RootDirectory, absolute);
            return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative) ? null : absolute;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void Initialize(string path, string schemaResource, long schemaVersion)
    {
        Directory.CreateDirectory(paths.DataDirectory);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        };

        using var connection = new SqliteConnection(connectionString.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        EnableJournalMode(command, path);

        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = ReadSql("read-schema-version.sql");
        long version = Convert.ToInt64(command.ExecuteScalar());
        if (version < 0 || version > schemaVersion)
            throw new InvalidDataException($"Unsupported database version for {Path.GetFileName(path)}.");

        if (version < schemaVersion)
        {
            command.CommandText = ReadSql(schemaResource);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // WAL needs the -wal/-shm sidecar files next to the database. A read-only or otherwise
    // restricted directory cannot provide them, so degrade to the rollback journal instead of
    // failing the whole database.
    private static void EnableJournalMode(SqliteCommand command, string path)
    {
        string? mode;
        try
        {
            command.CommandText = ReadSql("enable-wal.sql");
            mode = command.ExecuteScalar() as string;
        }
        catch (SqliteException)
        {
            mode = null;
        }

        if (string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            return;

        command.CommandText = ReadSql("enable-delete-journal.sql");
        if (!string.Equals(command.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SQLite could not configure the journal mode for {Path.GetFileName(path)}.");

#if DEBUG
        Trace.TraceWarning($"{Path.GetFileName(path)} could not enable WAL; falling back to the DELETE journal mode.");
#endif
    }

    internal static string ReadSql(string resource)
    {
        using var stream = typeof(LocalDatabases).Assembly.GetManifestResourceStream($"ArtifactVNManager.Sql.{resource}")
            ?? throw new InvalidOperationException($"Missing embedded SQLite script: {resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // 内嵌脚本命令的常用形态：创建命令、绑定事务、载入脚本文本。
    internal static SqliteCommand Command(SqliteConnection connection, string script, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ReadSql(script);
        return command;
    }
}
