using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using GalManager.Core.Library;
using GalManager.Infrastructure.Metadata;
using Microsoft.Data.Sqlite;

namespace GalManager.Infrastructure.Data;

public sealed class GameRepository(AppDataPaths paths)
{
    public GameDraft ReadForEdit(string id)
    {
        using var connection = Open(SqliteOpenMode.ReadOnly);
        return Find(connection, null, id).Game;
    }

    public string Add(GameDraft draft, VndbGame? metadata = null)
    {
        var game = Normalize(draft);
        var localStatus = Validate(game, previous: null);
        var id = Guid.NewGuid().ToString("N");
        var notePath = $"notes/{id}_{SafeTitle(game.Title)}.md";
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("create-library-game.sql");
        Bind(command, id, game, localStatus);
        command.Parameters.AddWithValue("$notes", notePath);
        command.Parameters.AddWithValue("$vndb_id", (object?)metadata?.Id ?? DBNull.Value);
        command.ExecuteNonQuery();

        var created = new List<string>(2);
        try
        {
            CreateFile(Path.Combine(paths.RootDirectory, notePath), "", created);
            string metadataJson = metadata is null ? "{}" : JsonSerializer.Serialize(metadata, VndbJsonContext.Default.VndbGame);
            CreateFile(Path.Combine(paths.RootDirectory, "games", id, "metadata.json"), metadataJson + "\n", created);
            transaction.Commit();
        }
        catch (Exception error)
        {
            var cleanupErrors = new List<Exception>();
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
                throw new AggregateException("无法清理本次入库创建的文件。", [error, .. cleanupErrors]);
            throw;
        }

        return id;
    }

    public void Update(string id, GameDraft original, GameDraft draft)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        var previous = Find(connection, transaction, id);
        if (previous.Game != original)
            throw new InvalidOperationException("这条游戏记录已更改，请重新打开编辑窗口。");

        var game = Normalize(draft, original);
        var localStatus = Validate(game, previous);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("update-library-game.sql");
        Bind(command, id, game, localStatus);
        command.ExecuteNonQuery();
        transaction.Commit();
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

    public void Remove(string id) => RemoveMany([id]);

    public void RemoveMany(IReadOnlyList<string> ids)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LocalDatabases.ReadSql("delete-library-game.sql");
        var parameter = command.Parameters.Add("$id", SqliteType.Text);
        foreach (string id in ids)
        {
            parameter.Value = id;
            ExecuteForGame(command);
        }
        transaction.Commit();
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
            row.GetString(11)), row.GetString(12));

        string? ReadText(int index) => row.IsDBNull(index) ? null : row.GetString(index);
    }

    private static void Bind(SqliteCommand command, string id, GameDraft game, string localStatus)
    {
        Set("$id", id);
        Set("$title", game.Title);
        Set("$original", game.OriginalTitle);
        Set("$translation", game.TranslatedTitle);
        Set("$developer", game.Developer);
        Set("$release_date", game.ReleaseDate);
        Set("$rating", game.Rating);
        Set("$cover", game.CoverPath);
        Set("$banner", game.BannerPath);
        Set("$directory", game.InstallDirectory);
        Set("$executable", game.ExecutablePath);
        Set("$arguments", game.LaunchArguments);
        Set("$status", game.Status);
        Set("$local_status", localStatus);
        Set("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        void Set(string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static GameDraft Normalize(GameDraft draft, GameDraft? previous = null) => draft with
    {
        Title = draft.Title.Trim(),
        OriginalTitle = Text(draft.OriginalTitle),
        TranslatedTitle = Text(draft.TranslatedTitle),
        Developer = Text(draft.Developer),
        ReleaseDate = draft.ReleaseDate == previous?.ReleaseDate ? draft.ReleaseDate : Text(draft.ReleaseDate),
        CoverPath = draft.CoverPath == previous?.CoverPath ? draft.CoverPath : Text(draft.CoverPath),
        BannerPath = draft.BannerPath == previous?.BannerPath ? draft.BannerPath : Text(draft.BannerPath),
        InstallDirectory = draft.InstallDirectory == previous?.InstallDirectory ? draft.InstallDirectory : Text(draft.InstallDirectory),
        ExecutablePath = draft.ExecutablePath == previous?.ExecutablePath ? draft.ExecutablePath : Text(draft.ExecutablePath),
        LaunchArguments = Text(draft.LaunchArguments),
    };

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

    private static string SafeTitle(string title)
    {
        const string invalid = "<>:\"/\\|?*";
        return string.Concat(title.EnumerateRunes().Take(48)
            .Select(rune => rune.IsAscii && (rune.Value < 32 || invalid.Contains((char)rune.Value)) ? "_" : rune.ToString()));
    }

    private static void CreateFile(string path, string content, List<string> created)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created.Add(path);
        using var writer = new StreamWriter(stream);
        writer.Write(content);
    }
}
