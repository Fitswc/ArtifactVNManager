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
    private void QueueRemovedBackdrops(SqliteConnection connection, SqliteTransaction transaction,
        string id, GamePresentation previous, GamePresentation saved, IReadOnlyCollection<string>? removedVndbBackdrops)
    {
        var kept = PresentationMedia(saved).Select(ResolvePresentationPath).OfType<string>()
            .ToHashSet(LocalGameScanner.PathComparer);
        var custom = CharacterPaths(previous).Concat(BackdropPaths(previous))
            .Select(path => ManagedBackdropFile(id, path, cached: false))
            .OfType<string>().Where(path => !kept.Contains(path)).Select(RelativeBackdropPath);
        // 移除 VNDB 背景只删缓存文件，不记排除名单：下次下载会把它重新补回图库。
        var cached = (removedVndbBackdrops ?? []).Select(path => ManagedBackdropFile(id, path, cached: true))
            .OfType<string>().Where(path => !kept.Contains(path)).Select(RelativeBackdropPath);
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

    public HashSet<string> ReadPendingBackdropPaths(string gameId)
    {
        using var connection = Open(SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path FROM pending_backdrop_deletions WHERE game_id = $id;";
        command.Parameters.AddWithValue("$id", gameId);
        using var rows = command.ExecuteReader();
        var paths = new HashSet<string>(LocalGameScanner.PathComparer);
        while (rows.Read())
            if (ResolvePresentationPath(rows.GetString(0)) is { } path)
                paths.Add(path);
        return paths;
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
                idParameter.Value = game.Key;
                foreach (var entry in game)
                {
                    string? path = ManagedBackdropFile(game.Key, entry.Path, cached: true)
                        ?? ManagedBackdropFile(game.Key, entry.Path, cached: false);
                    if (path is not null && !kept.Contains(path) && !TryDeleteBackdrop(game.Key, path))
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

    /// <summary>
    /// 缓存图库少了一张图后撤掉完成标记，下次打开详情页会重新补齐（已有的图仍然跳过）。
    /// </summary>
    private static void InvalidateGalleryCompletion(string deletedPath)
    {
        if (Path.GetDirectoryName(deletedPath) is not { } folder
            || !Path.GetFileName(folder).StartsWith("vndb-v", StringComparison.Ordinal))
            return;
        File.Delete(Path.Combine(folder, VndbGalleryCompleteMarker));
    }

    private bool TryDeleteBackdrop(string id, string path)
    {
        try
        {
            string directory = GameDataDirectory(id);
            if (!IsManagedDirectory(paths.RootDirectory) || !IsManagedDirectory(Path.GetDirectoryName(directory)!)
                || !IsManagedDirectory(directory) || !IsManagedDirectory(Path.GetDirectoryName(path)!))
                return true;

            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    return false;
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
            catch (FileNotFoundException)
            {
                // A previous attempt may have deleted the image before clearing the marker.
            }
            InvalidateGalleryCompletion(path);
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
                && (name == "backdrop.img" || name.StartsWith("character-", StringComparison.Ordinal) && name.EndsWith(".img", StringComparison.Ordinal)
                    || name.EndsWith("-backdrop.img", StringComparison.Ordinal)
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

    private static IEnumerable<string> CharacterPaths(GamePresentation presentation) =>
        (presentation.Characters ?? []).Select(character => character.LocalImagePath).OfType<string>();

    private static IEnumerable<string> PresentationMedia(GamePresentation presentation) => BackdropPaths(presentation)
        .Concat(new[] { presentation.OpeningVideoPath }.OfType<string>())
        .Concat((presentation.Characters ?? []).Select(character => character.LocalImagePath).OfType<string>());
}
