using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using Microsoft.Data.Sqlite;

namespace ArtifactVNManager.Infrastructure.Data;

public sealed partial class GameRepository(AppDataPaths paths)
{
    private static string CoverFile(string id) => $"games/{id}/cover.img";

    // Any image the scrapers serve is stored as-is: the bytes are what matters, the extension only
    // documents them. Decoding is content-based, so nothing downstream depends on the suffix.
    private static string ScrapedCoverFile(string id, ReadOnlySpan<byte> cover)
    {
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF];
        ReadOnlySpan<byte> gif = "GIF8"u8;
        ReadOnlySpan<byte> bmp = "BM"u8;

        if (cover.StartsWith(png))
            return $"games/{id}/cover.png";
        if (cover.StartsWith(jpeg))
            return $"games/{id}/cover.jpg";
        if (cover.Length > 12 && cover.StartsWith("RIFF"u8) && cover[8..12].SequenceEqual("WEBP"u8))
            return $"games/{id}/cover.webp";
        if (cover.StartsWith(gif))
            return $"games/{id}/cover.gif";
        if (cover.StartsWith(bmp))
            return $"games/{id}/cover.bmp";
        return CoverFile(id);
    }

    public void MigrateLegacyCovers(CancellationToken cancellationToken)
    {
        var replacements = new List<(string Path, string? Backup)>();
        WriteLibraryFiles((connection, transaction, created) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = LocalDatabases.ReadSql("read-legacy-covers.sql");
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    ids.Add(reader.GetString(0));

            command.CommandText = LocalDatabases.ReadSql("migrate-legacy-cover.sql");
            var idParameter = command.Parameters.Add("$id", SqliteType.Text);
            var pathParameter = command.Parameters.Add("$cover", SqliteType.Text);
            foreach (string id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(id, "N", out _))
                    continue;

                string oldPath = Path.Combine(paths.RootDirectory, "cache", "covers", $"{id}.img");
                if (!File.Exists(oldPath))
                    continue;

                string cover = CoverFile(id);
                ReplaceFile(Path.Combine(paths.RootDirectory, cover), stream => CopyArtwork(oldPath, stream), created, replacements);
                idParameter.Value = id;
                pathParameter.Value = cover;
                command.ExecuteNonQuery();
            }
            return true;
        }, replacements);
    }

    public string VndbArtworkDirectory(string id, string vndbId)
    {
        if (vndbId.Length < 2 || vndbId[0] != 'v'
            || vndbId.AsSpan(1).IndexOfAnyExceptInRange('0', '9') >= 0)
            throw new ArgumentException("VNDB 编号无效。", nameof(vndbId));

        return Path.Combine(GameDataDirectory(id), $"vndb-{vndbId}");
    }

    public bool TryCreateVndbArtworkDirectory(string id, string vndbId) =>
        TryCreateGameDirectory(id, VndbArtworkDirectory(id, vndbId));

    /// <summary>图库下载完成的标记文件。删掉缓存背景时一并清掉，下次下载才会把这张图补回来。</summary>
    public const string VndbGalleryCompleteMarker = "complete-png";

    public string CharacterPortraitDirectory(string id) => Path.Combine(GameDataDirectory(id), "cache", "portraits");

    public bool TryCreateCharacterPortraitDirectory(string id) => TryCreateGameDirectory(id, CharacterPortraitDirectory(id));

    private bool TryCreateGameDirectory(string id, string directory)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        // Hold the same SQLite write lock used by removal until the directory exists.
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("read-library-game-for-edit.sql");
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is null)
            return false;

        Directory.CreateDirectory(directory);
        transaction.Commit();
        return true;
    }

    private string GameDataDirectory(string id)
    {
        if (id.Length != 32 || !Guid.TryParseExact(id, "N", out _))
            throw new ArgumentException("游戏编号无效。", nameof(id));

        return Path.Combine(paths.RootDirectory, "games", id);
    }

    public string? FindOpeningVideo(string id)
    {
        string directory = GameDataDirectory(id);
        if (ResolvePresentationPath(ReadPresentation(id).OpeningVideoPath) is { } selected && File.Exists(selected))
            return selected;
        string path = OpeningVideoPath(directory);
        if (File.Exists(path))
            return path;

        string media = Path.GetDirectoryName(path)!;
        if (Directory.Exists(media))
        {
            string? video = Directory.EnumerateFiles(media)
                .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".mp4" or ".webm" or ".ts")
                .OrderBy(file => file, StringComparer.Ordinal)
                .FirstOrDefault();
            if (video is not null)
                return video;
        }

        string legacyPath = Path.Combine(directory, "opening.mp4");
        return File.Exists(legacyPath) ? legacyPath : null;
    }

    private static string OpeningVideoPath(string gameDirectory) => Path.Combine(gameDirectory, "medias", "opening.mp4");

    public bool TryStoreOpeningVideo(string id, string source) => WriteLibraryFiles((connection, transaction, created) =>
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("read-library-game-for-edit.sql");
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is null || FindOpeningVideo(id) is not null)
            return false;

        string extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".mp4" or ".webm" or ".ts") || new FileInfo(source).Length == 0)
            throw new InvalidDataException("下载的片头视频无效。");
        string destination = Path.ChangeExtension(OpeningVideoPath(GameDataDirectory(id)), extension);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(source, destination);
        created.Add(destination);
        return true;
    });

    public string? ReadDescription(string id)
    {
        if (ReadPresentation(id).Description is { } edited)
            return edited;
        using var document = ReadMetadata(id);
        return MetadataText(document, "description");
    }

    public (string? Description, ScrapedGameDetails? Details) ReadScrapedDetails(string id)
    {
        using var document = ReadMetadata(id);
        var details = ReadMetadataDetails(document);
        var ids = ReadMetadataScraperIds(document, details);
        if (!ids.IsEmpty)
            details = ids.ApplyTo(details);
        var presentation = ReadPresentation(id);
        if (presentation.Characters is { } characters)
            details = (details ?? new ScrapedGameDetails()) with
            {
                Characters = [.. characters.Select(character => character with
                {
                    LocalImagePath = ResolvePresentationPath(character.LocalImagePath)
                })]
            };
        return (presentation.Description ?? MetadataText(document, "description"), details);
    }

    public string? ResolvePresentationPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path, paths.RootDirectory);

    public GamePresentation ReadPresentation(string id)
    {
        try
        {
            using var stream = new FileStream(Path.Combine(GameDataDirectory(id), "presentation.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize(stream, ConfigJsonContext.Default.GamePresentation) ?? new();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
    }

    public string[] ReadScrapedCoverUrls(string id)
    {
        using var document = ReadMetadata(id);
        return [.. new[] { MetadataText(document, "coverOriginal"), MetadataText(document, "coverThumbnail") }.OfType<string>()];
    }

    private static JsonElement MetadataProperty(JsonDocument? document, string name) =>
        document?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(name, out var value)
            ? value : default;

    private static string? MetadataText(JsonDocument? document, string name) =>
        MetadataProperty(document, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static ScrapedGameDetails? ReadMetadataDetails(JsonDocument? metadata) =>
        MetadataProperty(metadata, "details") is { ValueKind: JsonValueKind.Object } value
            ? value.Deserialize(ConfigJsonContext.Default.ScrapedGameDetails) : null;

    private static ScraperGameIds ReadMetadataScraperIds(JsonDocument? metadata, ScrapedGameDetails? details)
    {
        string? source = MetadataText(metadata, "sourceId");
        string? externalId = MetadataText(metadata, "id");
        // Earlier VNDB records were saved without a sourceId field.
        if (source is null && externalId is ['v', _, ..] && externalId.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0)
            source = "vndb";
        return ScraperGameIds.From(source, externalId, details);
    }

    private JsonDocument? ReadMetadata(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || Path.GetFileName(id) != id || Path.IsPathRooted(id))
            throw new ArgumentException("游戏编号无效。", nameof(id));

        try
        {
            string path = Path.Combine(paths.RootDirectory, "games", id, "metadata.json");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonDocument.Parse(file);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public GameDraft ReadForEdit(string id)
    {
        using var connection = Open(SqliteOpenMode.ReadOnly);
        return Find(connection, null, id).Game;
    }

    public string Add(GameDraft draft, VndbGame? metadata = null) =>
        AddGame(draft, metadata is null ? null : ScrapedGame.FromVndb(metadata), cover: null);

    public string AddScrapedGame(GameDraft draft, ScrapedGame metadata, byte[]? cover = null, string? openingVideo = null)
    {
        ValidateMetadataIdentity(metadata);
        return AddGame(draft, metadata, cover, openingVideo);
    }

    private string AddGame(GameDraft draft, ScrapedGame? metadata, byte[]? cover, string? openingVideo = null)
    {
        var game = Normalize(draft);
        var localStatus = Validate(game, previous: null);
        return WriteLibraryFiles((connection, transaction, created) =>
        {
            EnsureGameNameAvailable(connection, transaction, game, metadata);
            string id = Insert(connection, transaction, created, game, localStatus, metadata, cover);
            if (openingVideo is not null)
                StoreOpeningVideo(id, openingVideo, created);
            return id;
        });
    }

    public IReadOnlyList<string> AddScannedGames(IReadOnlyList<GameScanCandidate> candidates) =>
        AddScannedGamesWithMetadata([.. candidates.Select(candidate => new ScannedGameImport(candidate))]);

    public IReadOnlyList<string> AddScannedGamesWithMetadata(IReadOnlyList<ScannedGameImport> imports) =>
        [.. ImportScannedGames(imports).Select(game => game.Id)];

    public IReadOnlyList<(string Id, string Title, string? VndbId)> ImportScannedGames(IReadOnlyList<ScannedGameImport> imports) =>
        [.. ImportScannedGamesWithExecutables(imports).Select(game => (game.Id, game.Title, game.VndbId))];

    public IReadOnlyList<(string Id, string Title, string? VndbId, string ExecutablePath)> ImportScannedGamesWithExecutables(
        IReadOnlyList<ScannedGameImport> imports) =>
        WriteLibraryFiles<IReadOnlyList<(string Id, string Title, string? VndbId, string ExecutablePath)>>((connection, transaction, created) =>
        {
            var known = new HashSet<string>(LocalGameScanner.PathComparer);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = LocalDatabases.ReadSql("read-library-executables.sql");
                using var rows = command.ExecuteReader();
                while (rows.Read())
                {
                    if (LocalGameExecutable.NormalizeAbsolutePath(rows.GetString(0)) is { } executable)
                        known.Add(executable);
                }
            }

            var newGames = new List<(GameDraft Game, string LocalStatus, ScannedGameImport Import)>(imports.Count);
            foreach (var import in imports)
            {
                var candidate = import.Candidate;
                string executable = LocalGameExecutable.NormalizeAbsolutePath(candidate.ExecutablePath)
                    ?? throw new ArgumentException("启动文件路径无效。");
                if (!known.Add(executable))
                    continue;
                if (import.Metadata is { } metadata)
                    ValidateMetadataIdentity(metadata);
                var draft = Normalize(GameDraft.ForImport(candidate.Title, import.Metadata, candidate.InstallDirectory,
                    executable, candidate.IsLikelyJapanese ? "ja" : null));
                newGames.Add((draft, Validate(draft, previous: null), import));
            }

            var imported = new List<(string Id, string Title, string? VndbId, string ExecutablePath)>(newGames.Count);
            var names = ReadGameNames(connection, transaction);
            foreach (var (game, localStatus, import) in newGames)
            {
                var metadata = import.Metadata;
                var keys = NameKeys(game, metadata);
                if (keys.Any(names.ContainsKey))
                    continue;

                string id = Insert(connection, transaction, created, game, localStatus, metadata, import.Cover);
                imported.Add((id, game.Title, metadata?.VndbId, import.Candidate.ExecutablePath));
                foreach (string key in keys)
                    names.TryAdd(key, game.Title);
            }
            return imported;
        });

    private static Dictionary<string, string> ReadGameNames(SqliteConnection connection, SqliteTransaction transaction,
        string? excludeId = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("read-library-game-names.sql");
        command.Parameters.AddWithValue("$exclude", (object?)excludeId ?? DBNull.Value);
        using var rows = command.ExecuteReader();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (rows.Read())
        {
            string title = rows.GetString(0);
            foreach (string key in GameNames.Keys(title, rows.IsDBNull(1) ? null : rows.GetString(1),
                         rows.IsDBNull(2) ? null : rows.GetString(2)))
                names.TryAdd(key, title);
        }
        return names;
    }

    private static HashSet<string> NameKeys(GameDraft game, ScrapedGame? metadata)
    {
        var keys = GameNames.Keys(game.Title, game.OriginalTitle, game.TranslatedTitle);
        if (metadata is not null)
            keys.UnionWith(GameNames.Keys(metadata));
        return keys;
    }

    private static void EnsureGameNameAvailable(SqliteConnection connection, SqliteTransaction transaction,
        GameDraft game, ScrapedGame? metadata = null, string? excludeId = null)
    {
        var names = ReadGameNames(connection, transaction, excludeId);
        foreach (string key in NameKeys(game, metadata))
            if (names.TryGetValue(key, out string? title))
                throw new InvalidOperationException($"「{title}」已在游戏库中。");
    }

    private static void ValidateMetadataIdentity(ScrapedGame metadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metadata.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(metadata.Id);
    }

    // SQLite 事务只负责数据库记录。调用方需登记新建和替换的文件，以便失败时恢复文件。
    private T WriteLibraryFiles<T>(Func<SqliteConnection, SqliteTransaction, List<string>, T> write,
        List<(string Path, string? Backup)>? replacements = null, List<string>? deleteAfterCommit = null)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        var created = new List<string>();
        T result;
        try
        {
            result = write(connection, transaction, created);
            transaction.Commit();
        }
        catch (Exception error)
        {
            var cleanupErrors = new List<Exception>();
            if (replacements is not null)
            {
                foreach (var (path, backup) in replacements.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (backup is null)
                            File.Delete(path);
                        else
                            File.Move(backup, path, overwrite: true);
                    }
                    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                    {
                        cleanupErrors.Add(failure);
                    }
                }
            }
            foreach (var path in created)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    cleanupErrors.Add(failure);
                }
            }
            if (cleanupErrors.Count != 0)
                throw new AggregateException("无法恢复本次写入涉及的文件。", [error, .. cleanupErrors]);
            throw;
        }

        if (replacements is not null)
        {
            foreach (var (_, backup) in replacements)
            {
                if (backup is null)
                    continue;
                try
                {
                    File.Delete(backup);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning(error.ToString());
                }
            }
        }
        if (deleteAfterCommit is not null)
        {
            // 事务已提交，旧封面不再被引用；此时删除才不会拖累回滚。
            foreach (string path in deleteAfterCommit)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"无法删除旧封面 {path}。{error.Message}");
                }
            }
        }
        return result;
    }

    /// <summary>同目录里与本次写入不同扩展名的旧封面，提交后清掉，避免 cover.img 与 cover.jpg 并存。</summary>
    private string[] StaleCoverFiles(string id, string coverPath)
    {
        string directory = GameDataDirectory(id);
        if (!Directory.Exists(directory))
            return [];

        string keep = Path.GetFileName(coverPath);
        return [.. Directory.EnumerateFiles(directory, "cover.*")
            .Where(path => Path.GetFileNameWithoutExtension(path).Equals("cover", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(path).Equals(keep, StringComparison.OrdinalIgnoreCase))];
    }

    private string Insert(SqliteConnection connection, SqliteTransaction transaction, List<string> created,
        GameDraft game, string localStatus, ScrapedGame? metadata, byte[]? cover = null)
    {
        var id = Guid.NewGuid().ToString("N");
        if (cover is { Length: > 0 } && game.CoverPath is null)
        {
            string coverPath = ScrapedCoverFile(id, cover);
            CreateFile(Path.Combine(paths.RootDirectory, coverPath), cover, created);
            game = game with { CoverPath = coverPath };
        }
        else
        {
            game = game with { CoverPath = CopyGameArtwork(game.CoverPath, CoverFile(id), created) };
        }
        game = game with { BannerPath = CopyGameArtwork(game.BannerPath, $"games/{id}/banner.img", created) };
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("create-library-game.sql");
        Bind(command, id, game, localStatus);
        BindMetadataIdentity(command, metadata);
        command.ExecuteNonQuery();
        AddScrapedTags(connection, transaction, id, metadata);

        CreateFile(Path.Combine(paths.RootDirectory, "games", id, "metadata.json"),
            SerializeMetadata(metadata), created);
        return id;
    }

    public void Update(string id, GameDraft original, GameDraft draft,
        GamePresentation? originalPresentation = null, GamePresentation? presentation = null,
        ScraperGameIds scraperIds = default, IReadOnlyCollection<string>? removedVndbBackdrops = null)
    {
        var replacements = new List<(string Path, string? Backup)>();
        var staleCovers = new List<string>();
        WriteLibraryFiles((connection, transaction, created) =>
        {
            var previous = Find(connection, transaction, id);
            if (previous.Game != original)
                throw new InvalidOperationException("这条游戏记录已更改，请重新打开编辑窗口。");
            var previousPresentation = presentation is null ? null : ReadPresentation(id);
            if (previousPresentation is not null && originalPresentation is not null &&
                JsonSerializer.Serialize(previousPresentation, ConfigJsonContext.Default.GamePresentation) !=
                JsonSerializer.Serialize(originalPresentation, ConfigJsonContext.Default.GamePresentation))
                throw new InvalidOperationException("游戏的展示内容已更改，请重新打开编辑窗口。");

            var game = Normalize(draft, original);
            if (!NameKeys(game, null).SetEquals(NameKeys(original, null)))
                EnsureGameNameAvailable(connection, transaction, game, excludeId: id);
            var localStatus = Validate(game, previous);
            if (game.CoverPath != original.CoverPath)
            {
                // 只有真的换上了新封面才清理旧文件；清空封面时保留原图，便于反悔。
                if (game.CoverPath is not null)
                    staleCovers.AddRange(StaleCoverFiles(id, CoverFile(id)));
                game = game with { CoverPath = CopyGameArtwork(game.CoverPath, CoverFile(id), created, replacements) };
            }
            if (game.BannerPath != original.BannerPath)
                game = game with { BannerPath = CopyGameArtwork(game.BannerPath, $"games/{id}/banner.img", created, replacements) };

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = LocalDatabases.ReadSql("update-library-game.sql");
            Bind(command, id, game, localStatus);
            command.ExecuteNonQuery();
            if (presentation is not null)
            {
                var saved = presentation with
                {
                    BackdropPath = CopyPresentationMedia(presentation.BackdropPath, "backdrop.img", video: false),
                    AdditionalBackdropPaths = presentation.AdditionalBackdropPaths?
                        .Select(path => CopyPresentationMedia(path, "backdrop.img", video: false))
                        .OfType<string>().ToArray(),
                    OpeningVideoPath = CopyPresentationMedia(presentation.OpeningVideoPath, "opening", video: true),
                    Characters = presentation.Characters?.Select((character, index) => character with
                    {
                        LocalImagePath = CopyPresentationMedia(character.LocalImagePath, $"character-{index}.img", video: false)
                    }).ToArray()
                };
                var bytes = JsonSerializer.SerializeToUtf8Bytes(saved, ConfigJsonContext.Default.GamePresentation);
                if (originalPresentation is null || !bytes.AsSpan().SequenceEqual(
                        JsonSerializer.SerializeToUtf8Bytes(originalPresentation, ConfigJsonContext.Default.GamePresentation)))
                    ReplaceFile(Path.Combine(GameDataDirectory(id), "presentation.json"), bytes, created, replacements);
                QueueRemovedBackdrops(connection, transaction, id, previousPresentation!, saved, removedVndbBackdrops);
            }
            if (!scraperIds.IsEmpty)
                SaveScraperIds(id, scraperIds, created, replacements);
            return true;

            string? CopyPresentationMedia(string? source, string name, bool video)
            {
                if (string.IsNullOrWhiteSpace(source))
                    return null;
                string fullPath = Path.GetFullPath(source, paths.RootDirectory);
                string directory = Path.Combine(GameDataDirectory(id), "presentation");
                string relative = Path.GetRelativePath(paths.RootDirectory, fullPath).Replace(Path.DirectorySeparatorChar, '/');
                if (Path.GetDirectoryName(fullPath) == directory)
                    return relative;
                if (video)
                {
                    string extension = Path.GetExtension(fullPath).ToLowerInvariant();
                    if (extension is not (".mp4" or ".webm" or ".ts") || new FileInfo(fullPath).Length == 0)
                        throw new InvalidDataException("请选择有效的 MP4、WebM 或 TS 片头视频。");
                    name += extension;
                }
                return CopyGameArtwork(fullPath, $"games/{id}/presentation/{Guid.NewGuid():N}-{name}", created, replacements);
            }
        }, replacements, staleCovers);
    }

    public string ApplyScrapedMetadata(string id, ScrapedGame metadata, byte[]? cover, string? openingVideo = null)
    {
        ValidateMetadataIdentity(metadata);
        var replacements = new List<(string Path, string? Backup)>();
        var staleCovers = new List<string>();
        return WriteLibraryFiles((connection, transaction, created) =>
        {
            var previous = Find(connection, transaction, id);
            var match = GameDraft.ForImport(previous.Game.Title, metadata, null, null);
            var game = Normalize(previous.Game with
            {
                Title = match.Title,
                OriginalTitle = match.OriginalTitle ?? previous.Game.OriginalTitle,
                TranslatedTitle = match.TranslatedTitle ?? previous.Game.TranslatedTitle,
                Developer = match.Developer ?? previous.Game.Developer,
                ReleaseDate = match.ReleaseDate ?? previous.Game.ReleaseDate,
                Rating = match.Rating ?? previous.Game.Rating
            }, previous.Game);
            EnsureGameNameAvailable(connection, transaction, game, metadata, excludeId: id);
            Validate(game, previous);

            if (cover is { Length: > 0 })
            {
                string coverPath = ScrapedCoverFile(id, cover);
                staleCovers.AddRange(StaleCoverFiles(id, coverPath));
                ReplaceFile(Path.Combine(paths.RootDirectory, coverPath), cover, created, replacements);
                game = game with { CoverPath = coverPath };
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = LocalDatabases.ReadSql("apply-scraped-metadata.sql");
            BindScrapedFields(command, id, game);
            BindMetadataIdentity(command, metadata);
            ExecuteForGame(command);
            AddScrapedTags(connection, transaction, id, metadata);

            ReplaceFile(Path.Combine(paths.RootDirectory, "games", id, "metadata.json"), SerializeMetadata(metadata, ReadPreviousScraperIds(id)),
                created, replacements);
            if (openingVideo is not null)
                StoreOpeningVideo(id, openingVideo, created);
            return game.Title;
        }, replacements, staleCovers);
    }

    private ScraperGameIds ReadPreviousScraperIds(string id)
    {
        try
        {
            using var metadata = ReadMetadata(id);
            return ReadMetadataScraperIds(metadata, ReadMetadataDetails(metadata));
        }
        catch (JsonException error)
        {
            Trace.TraceWarning($"重新刮削时无法保留原来的来源 ID。{error.Message}");
            return default;
        }
    }

    private void StoreOpeningVideo(string id, string source, List<string> created)
    {
        using var stream = File.OpenRead(source);
        if (stream.Length == 0)
            throw new InvalidDataException("下载的 OP 文件为空。");
        CreateFile(OpeningVideoPath(GameDataDirectory(id)), stream.CopyTo, created);
    }

    private void SaveScraperIds(string id, ScraperGameIds ids, List<string> created, List<(string Path, string? Backup)> replacements)
    {
        using var metadata = ReadMetadata(id);
        var details = ReadMetadataDetails(metadata);
        var stored = new ScraperGameIds(details?.VndbId, details?.YmgalId, details?.BangumiId);
        var merged = ReadMetadataScraperIds(metadata, details).WithFallback(ids);
        if (stored == merged)
            return;

        var root = metadata is null ? new JsonObject() : JsonNode.Parse(metadata.RootElement.GetRawText())!.AsObject();
        if (root["details"] is not JsonObject fields)
            root["details"] = fields = new JsonObject();
        if (merged.VndbId is { } vndbId)
            fields["vndbId"] = vndbId;
        if (merged.YmgalId is { } ymgalId)
            fields["ymgalId"] = ymgalId;
        if (merged.BangumiId is { } bangumiId)
            fields["bangumiId"] = bangumiId;

        ReplaceFile(Path.Combine(GameDataDirectory(id), "metadata.json"),
            Encoding.UTF8.GetBytes(root.ToJsonString(ConfigJsonContext.Default.Options) + "\n"), created, replacements);
    }

    private static byte[] SerializeMetadata(ScrapedGame? metadata, ScraperGameIds previousIds = default)
    {
        if (metadata is not null)
        {
            var ids = ScraperGameIds.From(metadata).WithFallback(previousIds);
            if (!ids.IsEmpty)
                metadata = metadata with { Details = ids.ApplyTo(metadata.Details) };
        }

        string json = metadata switch
        {
            null => "{}",
            { SourceId: "vndb" } => JsonSerializer.Serialize(metadata.ToVndbGame(), VndbJsonContext.Default.VndbGame),
            _ => JsonSerializer.Serialize(metadata, ConfigJsonContext.Default.ScrapedGame)
        };
        return Encoding.UTF8.GetBytes(json + "\n");
    }

    private static void BindMetadataIdentity(SqliteCommand command, ScrapedGame? metadata)
    {
        command.Parameters.AddWithValue("$vndb_id", (object?)metadata?.VndbId ?? DBNull.Value);
        command.Parameters.AddWithValue("$external_source", (object?)metadata?.SourceId ?? DBNull.Value);
        command.Parameters.AddWithValue("$external_id", (object?)metadata?.Id ?? DBNull.Value);
    }

    private static void AddScrapedTags(SqliteConnection connection, SqliteTransaction transaction, string id, ScrapedGame? metadata)
    {
        if (metadata?.Details?.Tags is not { Length: > 0 } tags)
            return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("add-scraped-tag.sql");
        command.Parameters.AddWithValue("$id", id);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        foreach (string tag in tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct())
        {
            name.Value = tag;
            command.ExecuteNonQuery();
        }
    }

    public void SetPlayStatus(string id, string status)
    {
        ValidatePlayStatus(status);
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = LocalDatabases.ReadSql("update-library-play-status.sql");
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        ExecuteForGame(command);
    }

    public void ApplyVndbPlayState(string id, string vndbId, VndbPlayState state)
    {
        if (state.Status is { } status)
            ValidatePlayStatus(status);
        if (state.Rating is { } rating && (!double.IsFinite(rating) || rating is < 1 or > 10))
            throw new ArgumentException("VNDB 个人评分必须在 1 到 10 之间。", nameof(state));
        if (state is { Status: null, Rating: null })
            return;

        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = LocalDatabases.ReadSql("sync-vndb-play-state.sql");
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$vndb_id", vndbId);
        command.Parameters.AddWithValue("$status", (object?)state.Status ?? DBNull.Value);
        command.Parameters.AddWithValue("$rating", (object?)state.Rating ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        ExecuteForGame(command);
    }

    public IReadOnlyList<string> Remove(string id) => RemoveMany([id]);

    /// <summary>Removes the games and returns IDs whose data directories still need cleanup.</summary>
    public IReadOnlyList<string> RemoveMany(IReadOnlyList<string> ids)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using (var transaction = connection.BeginTransaction())
        {
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = LocalDatabases.ReadSql("delete-library-game.sql");
            var gameId = delete.Parameters.Add("$id", SqliteType.Text);

            // 删除记录时一并登记待清理目录。即使提交后中断，下次清理时也能找到这些目录。
            using var enqueue = connection.CreateCommand();
            enqueue.Transaction = transaction;
            enqueue.CommandText = "INSERT OR IGNORE INTO pending_game_removals (game_id) VALUES ($id);";
            var pendingId = enqueue.Parameters.Add("$id", SqliteType.Text);
            foreach (string id in ids)
            {
                gameId.Value = id;
                ExecuteForGame(delete);
                pendingId.Value = id;
                enqueue.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        try
        {
            return CleanupPendingRemovals(connection, ids);
        }
        catch (SqliteException error)
        {
            Trace.TraceWarning("Cannot process committed game removals: {0}", error.Message);
            return ids;
        }
    }

    private static readonly int[] RetryDelays = [50, 150, 400];

    // Windows reports a locked file as ERROR_ACCESS_DENIED, so a short-lived antivirus or thumbnail
    // lock looks exactly like a permission error. A few retries absorb those holds.
    private static void RetryFileOperation(Action operation)
    {
        for (var attempt = 0;; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt >= RetryDelays.Length)
                    throw;
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }

    private bool TryDeleteGameDirectory(string id)
    {
        try
        {
            string directory = GameDataDirectory(id);
            RetryFileOperation(() =>
            {
                if (IsManagedDirectory(paths.RootDirectory) && IsManagedDirectory(Path.GetDirectoryName(directory)!)
                    && IsManagedDirectory(directory))
                    DeleteDirectoryTree(new DirectoryInfo(directory));
            });
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.TraceWarning("Cannot clean up data for removed game {0}: {1}", id, error.Message);
            return false;
        }
    }

    private static void DeleteDirectoryTree(DirectoryInfo directory)
    {
        foreach (var entry in directory.GetFileSystemInfos())
        {
            var attributes = File.GetAttributes(entry.FullName);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"无法安全删除重解析点：{entry.FullName}");

            if (entry is DirectoryInfo child)
                DeleteDirectoryTree(child);
            else
            {
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(entry.FullName, attributes & ~FileAttributes.ReadOnly);
                entry.Delete();
            }
        }
        directory.Delete();
    }

    /// <summary>Retries file cleanup for removals already committed to the library database.</summary>
    public void CleanupDeferredRemovals()
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        CleanupPendingRemovals(connection);
    }

    private List<string> CleanupPendingRemovals(SqliteConnection connection, IReadOnlyList<string>? ids = null)
    {
        // Hold the library write lock from the live-record check through file cleanup.
        using var transaction = connection.BeginTransaction(deferred: false);
        if (ids is null)
        {
            using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT game_id FROM pending_game_removals;";
            using var rows = read.ExecuteReader();
            var pending = new List<string>();
            while (rows.Read())
                pending.Add(rows.GetString(0));
            ids = pending;
        }

        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = """
                            SELECT EXISTS (SELECT 1 FROM pending_game_removals WHERE game_id = $id)
                               AND NOT EXISTS (SELECT 1 FROM games WHERE id = $id COLLATE NOCASE);
                            """;
        var checkedId = check.Parameters.Add("$id", SqliteType.Text);

        using var complete = connection.CreateCommand();
        complete.Transaction = transaction;
        complete.CommandText = "DELETE FROM pending_game_removals WHERE game_id = $id;";
        var completedId = complete.Parameters.Add("$id", SqliteType.Text);

        var deferred = new List<string>();
        foreach (string id in ids)
        {
            checkedId.Value = id;
            if (check.ExecuteScalar() is not 1L)
                continue;
            if (TryDeleteGameDirectory(id))
            {
                completedId.Value = id;
                complete.ExecuteNonQuery();
            }
            else
                deferred.Add(id);
        }
        transaction.Commit();
        return deferred;
    }

    private static bool IsManagedDirectory(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"无法安全删除游戏数据文件夹：{path}");
        return true;
    }

    private static void ExecuteForGame(SqliteCommand command)
    {
        if (command.ExecuteNonQuery() == 0)
            throw new InvalidOperationException("找不到这条游戏记录。请刷新游戏库。");
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = paths.LibraryDatabase, Mode = mode, ForeignKeys = true, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static (GameDraft Game, string LocalStatus) Find(SqliteConnection connection, SqliteTransaction? transaction, string id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("read-library-game-for-edit.sql");
        command.Parameters.AddWithValue("$id", id);
        using var row = command.ExecuteReader();
        if (!row.Read())
            throw new InvalidOperationException("找不到这条游戏记录。请刷新游戏库。");

        return (new GameDraft(row.GetString(0), ReadText(1), ReadText(2), ReadText(3), ReadText(4),
            row.IsDBNull(5) ? null : row.GetDouble(5), ReadText(6), ReadText(7), ReadText(8), ReadText(9), ReadText(10),
            row.GetString(11), ReadText(13), ReadText(14), ReadText(15)), row.GetString(12));

        string? ReadText(int index) => row.IsDBNull(index) ? null : row.GetString(index);
    }

    private static void Bind(SqliteCommand command, string id, GameDraft game, string localStatus)
    {
        BindScrapedFields(command, id, game);
        Set("$banner", game.BannerPath);
        Set("$directory", game.InstallDirectory);
        Set("$executable", game.ExecutablePath);
        Set("$arguments", game.LaunchArguments);
        Set("$walkthrough", game.WalkthroughPath);
        Set("$process_name", game.MonitoredProcessName);
        Set("$metadata_language", game.MetadataLanguage);
        Set("$status", game.Status);
        Set("$local_status", localStatus);
        void Set(string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static void BindScrapedFields(SqliteCommand command, string id, GameDraft game)
    {
        Set("$id", id);
        Set("$title", game.Title);
        Set("$original", game.OriginalTitle);
        Set("$translation", game.TranslatedTitle);
        Set("$developer", game.Developer);
        Set("$release_date", game.ReleaseDate);
        Set("$rating", game.Rating);
        Set("$cover", game.CoverPath);
        Set("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        void Set(string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static GameDraft Normalize(GameDraft draft, GameDraft? previous = null) => draft with
    {
        Title = draft.Title.Trim(),
        OriginalTitle = Text(draft.OriginalTitle),
        TranslatedTitle = Text(draft.TranslatedTitle),
        Developer = Text(draft.Developer),
        ReleaseDate = NormalizeChangedText(draft.ReleaseDate, previous?.ReleaseDate),
        CoverPath = NormalizeChangedText(draft.CoverPath, previous?.CoverPath),
        BannerPath = NormalizeChangedText(draft.BannerPath, previous?.BannerPath),
        InstallDirectory = NormalizeChangedText(draft.InstallDirectory, previous?.InstallDirectory),
        ExecutablePath = NormalizeChangedText(draft.ExecutablePath, previous?.ExecutablePath),
        LaunchArguments = Text(draft.LaunchArguments),
        WalkthroughPath = NormalizeChangedText(draft.WalkthroughPath, previous?.WalkthroughPath),
        MonitoredProcessName = NormalizeChangedText(draft.MonitoredProcessName, previous?.MonitoredProcessName),
        MetadataLanguage = Text(draft.MetadataLanguage),
    };

    // 编辑其他字段时保留已有日期和路径的原始值，包括旧版本写入的格式。
    private static string? NormalizeChangedText(string? value, string? previous) =>
        value == previous ? value : Text(value);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Validate(GameDraft game, (GameDraft Game, string LocalStatus)? previous)
    {
        if (game.Title.Length == 0)
            throw new ArgumentException("请输入游戏标题。");
        if (game.ReleaseDate != previous?.Game.ReleaseDate && game.ReleaseDate is { } date
            && GameReleaseDate.GetYear(date) is null)
            throw new ArgumentException("发行日期请使用 YYYY、YYYY-MM 或 YYYY-MM-DD 格式。");
        if (game.Rating is { } rating && (!double.IsFinite(rating) || rating is < 0 or > 10))
            throw new ArgumentException("评分必须在 0 到 10 之间。");
        if (game.Status != previous?.Game.Status)
            ValidatePlayStatus(game.Status);
        if (game.WalkthroughPath != previous?.Game.WalkthroughPath && game.WalkthroughPath is { } walkthrough
            && (!Path.IsPathFullyQualified(walkthrough) || !File.Exists(walkthrough)
                || Path.GetExtension(walkthrough).ToLowerInvariant() is not (".txt" or ".md" or ".pdf")))
            throw new ArgumentException("请选择现有的 .txt、.md 或 .pdf 攻略文件。");
        if (previous is { } saved && game.InstallDirectory == saved.Game.InstallDirectory && game.ExecutablePath == saved.Game.ExecutablePath)
            return saved.LocalStatus;
        if (game.InstallDirectory is null && game.ExecutablePath is null)
            return "not_installed";
        if (game.InstallDirectory is not { } directory || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new ArgumentException("请选择存在的本地游戏目录。");
        LocalGameExecutable.Validate(game.ExecutablePath);
        return "installed";
    }

    private static void ValidatePlayStatus(string status)
    {
        if (status is not ("want_to_play" or "playing" or "completed" or "on_hold" or "dropped"))
            throw new ArgumentException("请选择有效的游玩状态。");
    }

    private string? CopyGameArtwork(string? source, string relativePath, List<string> created,
        List<(string Path, string? Backup)>? replacements = null)
    {
        if (source is null)
            return null;

        string fullSource = Path.GetFullPath(source, paths.RootDirectory);
        string destination = Path.GetFullPath(relativePath, paths.RootDirectory);
        if (string.Equals(fullSource, destination, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return relativePath;

        if (replacements is null)
            CreateFile(destination, stream => CopyArtwork(fullSource, stream), created);
        else
            ReplaceFile(destination, stream => CopyArtwork(fullSource, stream), created, replacements);
        return relativePath;
    }

    private static void CopyArtwork(string path, Stream destination)
    {
        using var source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        source.CopyTo(destination);
    }

    private static void CreateFile(string path, byte[] content, List<string> created) =>
        CreateFile(path, stream => stream.Write(content), created);

    private static void CreateFile(string path, Action<Stream> write, List<string> created)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created.Add(path);
        write(stream);
    }

    private static void ReplaceFile(string path, byte[] content, List<string> created,
        List<(string Path, string? Backup)> replacements) =>
        ReplaceFile(path, stream => stream.Write(content), created, replacements);

    private static void ReplaceFile(string path, Action<Stream> write, List<string> created,
        List<(string Path, string? Backup)> replacements)
    {
        string staged = $"{path}.{Guid.NewGuid():N}.tmp";
        CreateFile(staged, write, created);
        string? backup = File.Exists(path) ? staged + ".bak" : null;
        if (backup is null)
            File.Move(staged, path);
        else
            File.Replace(staged, path, backup);
        replacements.Add((path, backup));
    }
}
