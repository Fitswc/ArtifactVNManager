using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Data;

public sealed partial class GameRepository
{
    public HashSet<string> ReadExcludedVndbBackdropKeys(string id, string directory) =>
        (ReadPresentation(id).ExcludedVndbBackdropPaths ?? [])
        .Select(ResolvePresentationPath).OfType<string>()
        .Where(path => LocalGameScanner.PathComparer.Equals(Path.GetDirectoryName(path), directory))
        .Select(path => Path.GetFileNameWithoutExtension(path))
        .Select(name => name[(name.IndexOf('-') + 1)..]).ToHashSet(StringComparer.Ordinal);

    public void PublishVndbArtwork(string id, string directory, string key, Action publish)
    {
        // Serialize the final cache rename with edits that exclude the same image.
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!ReadExcludedVndbBackdropKeys(id, directory).Contains(key))
            publish();
        transaction.Commit();
    }

    private string[]? NormalizeExcludedBackdrops(string id, string[]? excluded)
    {
        var normalized = (excluded ?? []).Select(path => ManagedBackdropFile(id, path, cached: true))
            .OfType<string>().Select(RelativeBackdropPath).Distinct(LocalGameScanner.PathComparer).ToArray();
        return normalized.Length != 0 ? normalized : null;
    }

    private void QueueRemovedBackdrops(SqliteConnection connection, SqliteTransaction transaction,
        string id, GamePresentation previous, GamePresentation saved)
    {
        var kept = PresentationMedia(saved).Select(ResolvePresentationPath).OfType<string>()
            .ToHashSet(LocalGameScanner.PathComparer);
        var custom = BackdropPaths(previous).Select(path => ManagedBackdropFile(id, path, cached: false))
            .OfType<string>().Where(path => !kept.Contains(path)).Select(RelativeBackdropPath);
        var cached = (saved.ExcludedVndbBackdropPaths ?? []).Except(previous.ExcludedVndbBackdropPaths ?? [],
            LocalGameScanner.PathComparer);
        var removed = custom.Concat(cached).Distinct(LocalGameScanner.PathComparer).ToArray();
        if (removed.Length == 0)
            return;

        using var enqueue = connection.CreateCommand();
        enqueue.Transaction = transaction;
        enqueue.CommandText = "INSERT OR IGNORE INTO pending_backdrop_deletions (game_id, path) VALUES ($id, $path);";
        enqueue.Parameters.AddWithValue("$id", id);
        var pathParameter = enqueue.Parameters.Add("$path", SqliteType.Text);
        foreach (string path in removed)
        {
            pathParameter.Value = path;
            enqueue.ExecuteNonQuery();
        }
    }

    public bool CleanupDeferredBackdrops(string? gameId = null)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = gameId is null ? "SELECT game_id, path FROM pending_backdrop_deletions;"
            : "SELECT game_id, path FROM pending_backdrop_deletions WHERE game_id = $id;";
        if (gameId is not null)
            read.Parameters.AddWithValue("$id", gameId);

        var pending = new List<(string Id, string Path)>();
        using (var rows = read.ExecuteReader())
            while (rows.Read())
                pending.Add((rows.GetString(0), rows.GetString(1)));

        using var complete = connection.CreateCommand();
        complete.Transaction = transaction;
        complete.CommandText = "DELETE FROM pending_backdrop_deletions WHERE game_id = $id AND path = $path;";
        var idParameter = complete.Parameters.Add("$id", SqliteType.Text);
        var pathParameter = complete.Parameters.Add("$path", SqliteType.Text);
        bool allRemoved = true;
        foreach (var game in pending.GroupBy(item => item.Id))
        {
            try
            {
                var presentation = ReadPresentation(game.Key);
                var kept = PresentationMedia(presentation).Select(ResolvePresentationPath).OfType<string>()
                    .ToHashSet(LocalGameScanner.PathComparer);
                var excluded = (presentation.ExcludedVndbBackdropPaths ?? []).ToHashSet(LocalGameScanner.PathComparer);
                idParameter.Value = game.Key;
                foreach (var entry in game)
                {
                    string? cached = ManagedBackdropFile(game.Key, entry.Path, cached: true);
                    string? path = cached ?? ManagedBackdropFile(game.Key, entry.Path, cached: false);
                    if (path is not null && !kept.Contains(path) && (cached is null || excluded.Contains(entry.Path))
                        && !TryDeleteBackdrop(game.Key, path))
                    {
                        allRemoved = false;
                        continue;
                    }
                    pathParameter.Value = entry.Path;
                    complete.ExecuteNonQuery();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Trace.TraceWarning($"无法读取游戏 {game.Key} 的待删除背景。{error.Message}");
                allRemoved = false;
            }
        }
        transaction.Commit();
        return allRemoved;
    }

    private bool TryDeleteBackdrop(string id, string path)
    {
        try
        {
            string directory = GameDataDirectory(id);
            if (!IsManagedDirectory(paths.RootDirectory) || !IsManagedDirectory(Path.GetDirectoryName(directory)!)
                || !IsManagedDirectory(directory) || !IsManagedDirectory(Path.GetDirectoryName(path)!))
                return true;

            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return false;
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"暂时无法删除游戏 {id} 的背景。{error.Message}");
            return false;
        }
    }

    private string? ManagedBackdropFile(string id, string path, bool cached)
    {
        if (ResolvePresentationPath(path) is not { } fullPath || Path.GetDirectoryName(fullPath) is not { } parent)
            return null;

        string directory = GameDataDirectory(id);
        string name = Path.GetFileName(fullPath);
        var comparer = LocalGameScanner.PathComparer;
        if (!cached)
            return comparer.Equals(parent, Path.Combine(directory, "presentation"))
                && (name == "backdrop.img" || name.EndsWith("-backdrop.img", StringComparison.Ordinal)
                    && Guid.TryParseExact(name[..^"-backdrop.img".Length], "N", out _)) ? fullPath : null;

        string cache = Path.GetFileName(parent);
        return comparer.Equals(Path.GetDirectoryName(parent), directory) && cache.StartsWith("vndb-v", StringComparison.Ordinal)
            && cache.Length > 6 && cache.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0
            && name.EndsWith(".png", StringComparison.Ordinal)
            && (name.StartsWith("landscape-", StringComparison.Ordinal) || name.StartsWith("artwork-", StringComparison.Ordinal))
                ? fullPath : null;
    }

    private string RelativeBackdropPath(string path) =>
        Path.GetRelativePath(paths.RootDirectory, path).Replace(Path.DirectorySeparatorChar, '/');

    private static IEnumerable<string> BackdropPaths(GamePresentation presentation) =>
        (presentation.AdditionalBackdropPaths ?? []).Concat(new[] { presentation.BackdropPath }.OfType<string>());

    private static IEnumerable<string> PresentationMedia(GamePresentation presentation) => BackdropPaths(presentation)
        .Concat(new[] { presentation.OpeningVideoPath }.OfType<string>())
        .Concat((presentation.Characters ?? []).Select(character => character.LocalImagePath).OfType<string>());
}
