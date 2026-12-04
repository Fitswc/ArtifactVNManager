using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using Xunit;
using static ArtifactVNManager.Core.Tests.SqliteFixture;

namespace ArtifactVNManager.Core.Tests;

public sealed class GameRepositoryTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArtifactVNManager-Crud-");
    private AppDataPaths Paths => new(_directory.FullName);

    [Fact]
    public void RecordWithoutLocalPathsCanBeReadAfterReopen()
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("  海边:来信  "));

        var reopened = new GameRepository(Paths).ReadForEdit(id);
        Assert.Equal(new GameDraft("海边:来信"), reopened);
        var game = Assert.Single(ReadLibraryGames());
        Assert.Equal(id, game.Id);
        Assert.Equal("not_installed", game.LocalStatus);
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));
        using var metadata = JsonDocument.Parse(File.ReadAllText(MetadataPath(id)));
        Assert.Equal(JsonValueKind.Object, metadata.RootElement.ValueKind);
    }

    [Fact]
    public void ImportedRecordKeepsVndbIdentityAndPartialReleaseDate()
    {
        var repository = Initialize();
        var metadata = new VndbGame("v123", "Game", "原名", "译名", "Studio", "2004-02", 8.5, "简介");
        var draft = new GameDraft("译名", "原名", "译名", "Studio", "2004-02", 8.5);
        string id = repository.Add(draft, metadata);

        Assert.Equal(draft, repository.ReadForEdit(id));
        using var connection = Open(Paths.LibraryDatabase);
        using var query = connection.CreateCommand();
        query.CommandText = ReadSql("game-repository-read-vndb-id.sql");
        query.Parameters.AddWithValue("$id", id);
        Assert.Equal("v123", query.ExecuteScalar());

        using var json = JsonDocument.Parse(File.ReadAllText(MetadataPath(id)));
        Assert.Equal("v123", json.RootElement.GetProperty("id").GetString());
        Assert.Equal("简介", json.RootElement.GetProperty("description").GetString());
        Assert.Equal(2004, GameReleaseDate.GetYear("2004"));
        Assert.Null(GameReleaseDate.GetYear("2004-13"));
    }

    [Fact]
    public void ScrapedRecordStoresProviderIdentityMetadataAndCachedCover()
    {
        var repository = Initialize();
        var metadata = new ScrapedGame("bangumi", "13", "游戏", Description: "原始简介");
        byte[] cover = [1, 2, 3];
        string id = repository.AddScrapedGame(new GameDraft("游戏"), metadata, cover);

        var game = Assert.Single(new LocalDatabases(Paths).ReadLibraryGames(TestContext.Current.CancellationToken));
        Assert.Equal(id, game.Id);
        Assert.Equal("bangumi", game.ExternalSource);
        Assert.Equal("13", game.ExternalId);
        Assert.Null(game.VndbId);
        Assert.Equal($"games/{id}/cover.img", repository.ReadForEdit(id).CoverPath);
        Assert.Equal(cover, File.ReadAllBytes(Assert.IsType<string>(game.CoverPath)));
        using var json = JsonDocument.Parse(File.ReadAllText(MetadataPath(id)));
        Assert.Equal("bangumi", json.RootElement.GetProperty("sourceId").GetString());
        Assert.Equal("原始简介", json.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void DeduplicatesByNameAcrossSourcesAndPersistsMixedDetailsAndVndbLink()
    {
        var repository = Initialize();
        var metadata = new ScrapedGame("mixed", "vndb:v17", "The Novel", OriginalTitle: "Ｔｈｅ  Novel",
            ChineseTitle: "小说", Details: new ScrapedGameDetails(Tags: ["Drama"], LengthMinutes: 600, VndbId: "v17"));
        string id = repository.AddScrapedGame(GameDraft.ForImport("小说", metadata, null, null), metadata);
        Assert.Throws<InvalidOperationException>(() => repository.AddScrapedGame(new GameDraft("the novel"),
            new ScrapedGame("bangumi", "70", "the novel")));
        Assert.Throws<InvalidOperationException>(() => repository.Add(new GameDraft("小说")));
        var item = Assert.Single(new LocalDatabases(Paths).ReadLibraryGames(TestContext.Current.CancellationToken));
        Assert.Equal("v17", item.VndbId);
        Assert.Equal("Drama", Assert.Single(item.Tags));
        Assert.Equal(600, repository.ReadScrapedDetails(id).Details?.LengthMinutes);

        // Identifiers still identify provider records and do not decide whether names are duplicates.
        repository.AddScrapedGame(new GameDraft("Other Novel"), new ScrapedGame("mixed", metadata.Id, "Other Novel"));
    }

    [Fact]
    public void ApplyingScrapedMetadataUpdatesTheExistingGameAndItsFiles()
    {
        var repository = Initialize();
        string executable = CreateExecutable();
        var draft = new GameDraft("旧标题", Developer: "旧开发商", InstallDirectory: Paths.RootDirectory,
            ExecutablePath: executable, LaunchArguments: "--windowed", Status: "playing", MonitoredProcessName: "game");
        string id = repository.AddScrapedGame(draft, new ScrapedGame("bangumi", "13", draft.Title), [1]);
        string note = CreateLegacyNote(id, "私人笔记");

        byte[] cover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII=");
        repository.ApplyScrapedMetadata(id, new ScrapedGame("vndb", "v17", "新标题", OriginalTitle: "原名",
            ReleaseDate: "2004-02", Rating: 8.5, Description: "新简介"), cover);

        var game = Assert.Single(new LocalDatabases(Paths).ReadLibraryGames(TestContext.Current.CancellationToken));
        Assert.Equal(id, game.Id);
        Assert.Equal("vndb", game.ExternalSource);
        Assert.Equal("v17", game.ExternalId);
        Assert.Equal("v17", game.VndbId);
        Assert.Equal(cover, File.ReadAllBytes(Assert.IsType<string>(game.CoverPath)));
        Assert.Equal(draft with
        {
            Title = "新标题", OriginalTitle = "原名", ReleaseDate = "2004-02", Rating = 8.5,
            CoverPath = $"games/{id}/cover.png"
        }, repository.ReadForEdit(id));
        using var json = JsonDocument.Parse(File.ReadAllText(MetadataPath(id)));
        Assert.Equal("新简介", json.RootElement.GetProperty("description").GetString());
        Assert.Equal("私人笔记", File.ReadAllText(note));
        Assert.Single(Directory.GetFiles(Path.Combine(Paths.RootDirectory, "games", id), "*.png"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavesTheOpeningVideoWithTheGameAndRollsBackIfTheDownloadIsMissing(bool update)
    {
        var repository = Initialize();
        var metadata = new ScrapedGame("vndb", "v17", "新标题");
        var draft = new GameDraft(metadata.Title);
        string source = Path.Combine(Paths.RootDirectory, "download.mp4");
        string? original = update ? repository.Add(new GameDraft("旧标题")) : null;

        string Save() => original is null ? repository.AddScrapedGame(draft, metadata, openingVideo: source)
            : repository.ApplyScrapedMetadata(original, metadata, null, source);

        Assert.Throws<FileNotFoundException>(() => Save());
        if (original is not null)
            Assert.Equal("旧标题", repository.ReadForEdit(original).Title);
        else
            Assert.Empty(new LocalDatabases(Paths).ReadLibraryGames(TestContext.Current.CancellationToken));

        byte[] download = [1, 2, 3];
        File.WriteAllBytes(source, download);
        string saved = Save();
        string id = original ?? saved;
        Assert.Equal("新标题", repository.ReadForEdit(id).Title);
        Assert.Equal(download, File.ReadAllBytes(Assert.IsType<string>(new GameRepository(Paths).FindOpeningVideo(id))));
    }

    [Fact]
    public void RemovingOpeningVideosFallsBackToRemainingFilesWithoutChangingTheGame()
    {
        var repository = Initialize();
        var draft = new GameDraft("片头测试");
        string id = repository.Add(draft);
        string game = Path.Combine(Paths.RootDirectory, "games", id);
        string media = Directory.CreateDirectory(Path.Combine(game, "medias")).FullName;
        string current = Path.Combine(media, "opening.mp4");
        string oldSteam = Path.Combine(media, "00000000000000000000000000000001.ts");
        string legacy = Path.Combine(game, "opening.mp4");
        File.WriteAllBytes(current, [1]);
        File.WriteAllBytes(oldSteam, [2]);
        File.WriteAllBytes(legacy, [3]);

        Assert.Equal(current, repository.FindOpeningVideo(id));
        File.Delete(current);
        Assert.Equal(oldSteam, repository.FindOpeningVideo(id));
        File.Delete(oldSteam);
        Assert.Equal(legacy, repository.FindOpeningVideo(id));
        File.Delete(legacy);
        Assert.Null(repository.FindOpeningVideo(id));
        Assert.Equal(draft, repository.ReadForEdit(id));
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".webm")]
    [InlineData(".ts")]
    public void StoresOpeningVideoWithoutOverwritingTheExistingFile(string extension)
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("片头测试"));
        string source = Path.Combine(Paths.RootDirectory, $"download{extension}");
        string stored = Path.Combine(Paths.RootDirectory, "games", id, "medias", $"opening{extension}");
        File.WriteAllBytes(source, [1, 2, 3]);

        Assert.True(repository.TryStoreOpeningVideo(id, source));
        Assert.Equal(stored, repository.FindOpeningVideo(id));
        Assert.False(File.Exists(source));

        File.WriteAllBytes(source, [4]);
        Assert.False(repository.TryStoreOpeningVideo(id, source));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(stored));
        Assert.True(File.Exists(source));
    }

    [Theory]
    [InlineData(".mp4", 0)]
    [InlineData(".mkv", 1)]
    public void RejectsEmptyOrUnsupportedOpeningVideoWithoutChangingGameFiles(string extension, int size)
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("片头测试"));
        string source = Path.Combine(Paths.RootDirectory, $"download{extension}");
        File.WriteAllBytes(source, new byte[size]);

        Assert.Throws<InvalidDataException>(() => repository.TryStoreOpeningVideo(id, source));
        Assert.Null(repository.FindOpeningVideo(id));
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "games", id, "medias")));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void LateOpeningVideoDownloadDoesNotRecreateRemovedGameDirectory()
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("片头测试"));
        string source = Path.Combine(Paths.RootDirectory, "download.mp4");

        Assert.Empty(repository.Remove(id));
        File.WriteAllBytes(source, [1]);
        Assert.False(repository.TryStoreOpeningVideo(id, source));
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "games", id)));
    }

    [Fact]
    public void FailedMetadataWriteRestoresThePreviousCoverAndLibraryRecord()
    {
        var repository = Initialize();
        var original = new ScrapedGame("bangumi", "13", "旧标题");
        string id = repository.AddScrapedGame(new GameDraft(original.Title), original, [1]);
        string metadata = MetadataPath(id);
        File.Move(metadata, metadata + ".fixture");
        Directory.CreateDirectory(metadata);

        var error = Record.Exception(() => repository.ApplyScrapedMetadata(id, new ScrapedGame("bangumi", "14", "新标题"), [2]));

        Assert.NotNull(error);
        Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
        var game = Assert.Single(new LocalDatabases(Paths).ReadLibraryGames(TestContext.Current.CancellationToken));
        Assert.Equal(original.Title, game.Title);
        Assert.Equal(original.Id, game.ExternalId);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Assert.IsType<string>(game.CoverPath)));
        Assert.Single(Directory.GetFiles(Path.Combine(Paths.RootDirectory, "games", id), "*.img"));
    }

    [Fact]
    public void VndbPlayStateUpdatesOnlyPresentFieldsForTheLinkedEntry()
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("游戏", Rating: 8.5, Status: "playing"),
            new VndbGame("v17", "游戏", null, null, null, null, 9, "原始简介"));
        string before = File.ReadAllText(MetadataPath(id));
        string note = CreateLegacyNote(id, "私人笔记");

        Assert.Throws<InvalidOperationException>(() => repository.ApplyVndbPlayState(id, "v18", new VndbPlayState("dropped", 3)));
        Assert.Equal("playing", repository.ReadForEdit(id).Status);
        repository.ApplyVndbPlayState(id, "v17", new VndbPlayState("completed", null));
        Assert.Equal(8.5, repository.ReadForEdit(id).Rating);
        repository.ApplyVndbPlayState(id, "v17", new VndbPlayState(null, 7.4));
        var game = new LocalDatabases(Paths).ReadLibraryGames(TestContext.Current.CancellationToken).Single();
        Assert.Equal("v17", game.VndbId);
        Assert.Equal("completed", game.Status);
        Assert.Equal(7.4, game.Rating);
        Assert.Equal(before, File.ReadAllText(MetadataPath(id)));
        Assert.Equal("私人笔记", File.ReadAllText(note));
    }

    [Fact]
    public void EditingLocalGameKeepsIdentityAndExistingUserData()
    {
        var repository = Initialize();
        string executable = CreateExecutable();
        string id = repository.Add(new GameDraft("最初的标题", InstallDirectory: Paths.RootDirectory, ExecutablePath: executable));
        string note = CreateLegacyNote(id, "# 个人笔记");
        File.WriteAllText(MetadataPath(id), "{\"description\":\"现有简介\"}");
        using (var library = Open(Paths.LibraryDatabase))
        using (var seed = library.CreateCommand())
        {
            seed.CommandText = ReadSql("game-repository-seed-edit.sql");
            seed.Parameters.AddWithValue("$id", id);
            seed.ExecuteNonQuery();
        }

        var original = repository.ReadForEdit(id);
        File.Delete(executable);
        repository.Update(id, original, original with { Title = "新的标题", Rating = 8.5, Status = "completed" });

        var game = Assert.Single(ReadLibraryGames());
        Assert.Equal(id, game.Id);
        Assert.Equal("新的标题", game.Title);
        Assert.Equal(executable, game.ExecutablePath);
        Assert.Equal("missing_path", game.LocalStatus);
        Assert.Equal(123, game.PlaytimeSeconds);
        Assert.Equal(8.5, game.Rating);
        Assert.Equal("completed", repository.ReadForEdit(id).Status);
        Assert.Equal(note, Assert.Single(Directory.GetFiles(Path.Combine(Paths.RootDirectory, "notes"))));
        Assert.Equal("# 个人笔记", File.ReadAllText(note));
        Assert.Equal("{\"description\":\"现有简介\"}", File.ReadAllText(MetadataPath(id)));
        Assert.Equal("custom", Scalar(Paths.LibraryDatabase, "game-repository-read-process.sql"));
    }

    [Fact]
    public void RebindingMissingGameKeepsMetadataNotesAndSessionAndClearsProcessOverride()
    {
        var repository = Initialize();
        string executable = CreateExecutable();
        string id = repository.Add(new GameDraft("本地游戏", Developer: "Studio", InstallDirectory: Paths.RootDirectory,
            ExecutablePath: executable, MonitoredProcessName: "legacy.exe"));
        string note = CreateLegacyNote(id, "# 个人笔记");
        File.WriteAllText(MetadataPath(id), """{"description":"已保存的简介"}""");
        using (var telemetry = Open(Paths.TelemetryDatabase))
        using (var session = telemetry.CreateCommand())
        {
            session.CommandText = ReadSql("game-repository-seed-session.sql");
            session.Parameters.AddWithValue("$id", id);
            session.ExecuteNonQuery();
        }
        string other = Directory.CreateDirectory(Path.Combine(Paths.RootDirectory, "moved")).FullName;
        string moved = Path.Combine(other, Path.GetFileName(executable));
        File.Move(executable, moved);
        new LocalDatabases(Paths).InitializeLibrary();

        var missing = Assert.Single(ReadLibraryGames());
        Assert.Equal("missing_path", missing.LocalStatus);
        Assert.Equal(executable, missing.ExecutablePath);
        string walkthrough = Path.Combine(other, "攻略.md");
        File.WriteAllText(walkthrough, "# 攻略");
        var original = repository.ReadForEdit(id);
        repository.Update(id, original, original with
        {
            ExecutablePath = moved, InstallDirectory = other, WalkthroughPath = walkthrough, MonitoredProcessName = null
        });

        var installed = Assert.Single(ReadLibraryGames());
        Assert.Equal(id, installed.Id);
        Assert.Equal("installed", installed.LocalStatus);
        Assert.Equal("Studio", installed.Developer);
        Assert.Equal(moved, installed.ExecutablePath);
        Assert.Equal(walkthrough, repository.ReadForEdit(id).WalkthroughPath);
        Assert.Null(repository.ReadForEdit(id).MonitoredProcessName);
        Assert.Equal(60L, Scalar(Paths.TelemetryDatabase, "game-repository-read-duration.sql"));
        Assert.Equal("""{"description":"已保存的简介"}""", File.ReadAllText(MetadataPath(id)));
        Assert.Equal("# 个人笔记", File.ReadAllText(note));
    }

    [Fact]
    public void ScanImportSkipsKnownPathsAndRollsBackIfAMarkedGameDisappears()
    {
        var repository = Initialize();
        string installed = CreateExecutable();
        string candidatePath = Path.Combine(Paths.RootDirectory, "candidate.exe");
        string missingPath = Path.Combine(Paths.RootDirectory, "missing.exe");
        File.WriteAllText(candidatePath, "");
        string id = repository.Add(new GameDraft("已有游戏", InstallDirectory: Paths.RootDirectory, ExecutablePath: installed));
        var stalePreview = LocalGameScanner.Scan(Paths.RootDirectory, [], CancellationToken.None).Candidates;
        var missing = new GameScanCandidate("已移动", Paths.RootDirectory, missingPath, null, false, false, false);

        Assert.Throws<ArgumentException>(() => repository.AddScannedGames([.. stalePreview, missing]));
        Assert.Equal(id, Assert.Single(ReadLibraryGames()).Id);
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));

        var imported = Assert.Single(repository.AddScannedGames([.. stalePreview, .. stalePreview]));
        Assert.Equal(candidatePath, repository.ReadForEdit(imported).ExecutablePath);
        Assert.Empty(repository.AddScannedGames(stalePreview));
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));
        var reopened = LocalGameScanner.Scan(Paths.RootDirectory, [installed, candidatePath], CancellationToken.None);
        Assert.Equal(2, reopened.Candidates.Count(candidate => candidate.IsAlreadyInLibrary));
    }

    [Fact]
    public void RemovalDeletesManagedGameDirectoryAndKeepsInstallationNotesAndPlayHistory()
    {
        var repository = Initialize();
        string executable = CreateExecutable();
        string id = repository.Add(new GameDraft("本地游戏", InstallDirectory: Paths.RootDirectory, ExecutablePath: executable));
        string note = CreateLegacyNote(id, "# 原有笔记");
        string folder = Path.GetDirectoryName(MetadataPath(id))!;
        string gallery = repository.VndbArtworkDirectory(id, "v17");
        Assert.True(repository.TryCreateVndbArtworkDirectory(id, "v17"));
        File.WriteAllText(Path.Combine(gallery, "artwork.img"), "cached artwork");
        string other = repository.Add(new GameDraft("其他游戏"));
        using (var telemetry = Open(Paths.TelemetryDatabase))
        using (var session = telemetry.CreateCommand())
        {
            session.CommandText = ReadSql("game-repository-seed-session.sql");
            session.Parameters.AddWithValue("$id", id);
            session.ExecuteNonQuery();
        }

        repository.Remove(id);

        Assert.Equal(other, Assert.Single(ReadLibraryGames()).Id);
        Assert.Throws<InvalidOperationException>(() => repository.ReadForEdit(id));
        Assert.True(File.Exists(executable));
        Assert.Equal("# 原有笔记", File.ReadAllText(note));
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(MetadataPath(other)));
        Assert.False(repository.TryCreateVndbArtworkDirectory(id, "v17"));
        Assert.False(Directory.Exists(folder));
        Assert.Equal(60L, Scalar(Paths.TelemetryDatabase, "game-repository-read-duration.sql"));
    }

    [Fact]
    public void ChangingPlayStatusUpdatesOnlyTheTargetRecord()
    {
        var repository = Initialize();
        string target = repository.Add(new GameDraft("目标游戏", Rating: 8));
        string other = repository.Add(new GameDraft("其他游戏"));
        var before = repository.ReadForEdit(target);

        repository.SetPlayStatus(target, "completed");

        Assert.Equal(before with { Status = "completed" }, repository.ReadForEdit(target));
        Assert.Equal("want_to_play", repository.ReadForEdit(other).Status);
        var game = Assert.Single(ReadLibraryGames(), game => game.Id == target);
        Assert.Equal("completed", game.Status);
        Assert.Throws<ArgumentException>(() => repository.SetPlayStatus(target, "unknown"));
        Assert.Throws<InvalidOperationException>(() => repository.SetPlayStatus("missing", "playing"));
        Assert.Equal("completed", repository.ReadForEdit(target).Status);
    }

    [Fact]
    public void BatchRemovalRollsBackWhenARecordHasAlreadyBeenRemoved()
    {
        var repository = Initialize();
        string first = repository.Add(new GameDraft("第一项"));
        string second = repository.Add(new GameDraft("第二项"));

        Assert.Throws<InvalidOperationException>(() => repository.RemoveMany([first, "missing", second]));
        Assert.Equal("第一项", repository.ReadForEdit(first).Title);
        Assert.Equal("第二项", repository.ReadForEdit(second).Title);
        Assert.True(File.Exists(MetadataPath(first)));
        Assert.True(File.Exists(MetadataPath(second)));

        repository.RemoveMany([first, second]);

        Assert.Empty(ReadLibraryGames());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Paths.RootDirectory, "games")));
    }

    [Fact]
    public void BatchRemovalRetriesBlockedFolderCleanupOnStartup()
    {
        var repository = Initialize();
        string first = repository.Add(new GameDraft("第一项"));
        string second = repository.Add(new GameDraft("第二项"));
        string secondDirectory = Path.GetDirectoryName(MetadataPath(second))!;
        Directory.Move(secondDirectory, secondDirectory + ".saved");
        File.WriteAllText(secondDirectory, "冲突文件");

        Assert.Equal(second, Assert.Single(repository.RemoveMany([first, second])));

        Assert.Empty(ReadLibraryGames());
        Assert.False(File.Exists(MetadataPath(first)));
        Assert.Equal("冲突文件", File.ReadAllText(secondDirectory));

        File.Delete(secondDirectory);
        Directory.Move(secondDirectory + ".saved", secondDirectory);
        new GameRepository(Paths).CleanupDeferredRemovals();
        Assert.False(Directory.Exists(secondDirectory));
    }

    [Fact]
    public void ConcurrentEditRejectsStaleForm()
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("原标题"));
        var original = repository.ReadForEdit(id);
        repository.Update(id, original, original with { Title = "先保存的标题" });

        Assert.Throws<InvalidOperationException>(() => repository.Update(id, original, original with { Title = "旧窗口的标题" }));
        Assert.Equal("先保存的标题", repository.ReadForEdit(id).Title);
    }

    [Fact]
    public void FailedInitialFileWriteRollsBackRecord()
    {
        var repository = Initialize();
        string games = Path.Combine(Paths.RootDirectory, "games");
        File.WriteAllText(games, "用户已有文件");

        Assert.ThrowsAny<IOException>(() => repository.Add(new GameDraft("无法保存")));

        Assert.Empty(ReadLibraryGames());
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));
        Assert.Equal("用户已有文件", File.ReadAllText(games));
    }

    [Fact]
    public void MissingNewExecutableIsRejectedBeforeCreatingAnyFiles()
    {
        var repository = Initialize();
        var draft = new GameDraft("不可用游戏", InstallDirectory: Paths.RootDirectory,
            ExecutablePath: Path.Combine(Paths.RootDirectory, "missing.exe"));

        Assert.Throws<ArgumentException>(() => repository.Add(draft));
        Assert.Empty(ReadLibraryGames());
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(10.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidRatingLeavesTheOriginalRecordIntact(double rating)
    {
        var repository = Initialize();
        string id = repository.Add(new GameDraft("已入库", Rating: 6.5));
        var original = repository.ReadForEdit(id);

        Assert.Throws<ArgumentException>(() => repository.Update(id, original, original with { Rating = rating }));

        Assert.Equal(original, repository.ReadForEdit(id));
    }

    [Theory]
    [InlineData(" ", "2024-02")]
    [InlineData("新游戏", "2024-02-30")]
    public void InvalidTitleOrReleaseDateDoesNotCreateAnEntry(string title, string releaseDate)
    {
        var repository = Initialize();

        Assert.Throws<ArgumentException>(() => repository.Add(new GameDraft(title, ReleaseDate: releaseDate)));

        Assert.Empty(ReadLibraryGames());
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "games")));
    }

    [Fact]
    public void InvalidInstallDirectoryDoesNotConvertAMetadataOnlyGame()
    {
        var repository = Initialize();
        var original = new GameDraft("仅记录");
        string id = repository.Add(original);
        string executable = CreateExecutable();
        var draft = original with { InstallDirectory = Path.Combine(Paths.RootDirectory, "not-installed"), ExecutablePath = executable };

        Assert.Throws<ArgumentException>(() => repository.Update(id, original, draft));

        Assert.Equal(original, repository.ReadForEdit(id));
        Assert.Equal("not_installed", Assert.Single(ReadLibraryGames()).LocalStatus);
        Assert.True(File.Exists(executable));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("missing")]
    [InlineData("unsupported")]
    public void AnInvalidWalkthroughDoesNotReplaceAnExistingLink(string invalidPath)
    {
        var repository = Initialize();
        string current = Path.Combine(Paths.RootDirectory, "攻略.md");
        string unsupported = CreateExecutable();
        File.WriteAllText(current, "# 攻略");
        var original = new GameDraft("已入库", WalkthroughPath: current);
        string id = repository.Add(original);
        string replacement = invalidPath switch
        {
            "relative" => "攻略.md",
            "missing" => Path.Combine(Paths.RootDirectory, "missing.pdf"),
            _ => unsupported
        };

        Assert.Throws<ArgumentException>(() => repository.Update(id, original, original with { WalkthroughPath = replacement }));

        Assert.Equal(original, repository.ReadForEdit(id));
        Assert.Equal("# 攻略", File.ReadAllText(current));
    }

    [Fact]
    public async Task ConcurrentImportsOfTheSameScanCandidateCreateOneEntry()
    {
        Initialize();
        string executable = CreateExecutable();
        var candidate = new GameScanCandidate("作品かな", Paths.RootDirectory, executable, "Kirikiri", true, false, true);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string[]> first = ImportAsync();
        Task<string[]> second = ImportAsync();
        start.SetResult();

        string id = Assert.Single((await Task.WhenAll(first, second)).SelectMany(ids => ids));
        var game = Assert.Single(ReadLibraryGames());
        Assert.Equal(id, game.Id);
        Assert.Equal("ja", new GameRepository(Paths).ReadForEdit(id).MetadataLanguage);
        Assert.False(Directory.Exists(Path.Combine(Paths.RootDirectory, "notes")));
        Assert.True(File.Exists(MetadataPath(id)));

        async Task<string[]> ImportAsync()
        {
            await start.Task.ConfigureAwait(false);
            return new GameRepository(Paths).AddScannedGames([candidate]).ToArray();
        }
    }

    private GameRepository Initialize()
    {
        var databases = new LocalDatabases(Paths);
        databases.InitializeLibrary();
        databases.InitializeTelemetry();
        return new GameRepository(Paths);
    }

    private string CreateExecutable()
    {
        string executable = Path.Combine(Paths.RootDirectory, "game.exe");
        File.WriteAllText(executable, "fixture");
        return executable;
    }

    private string CreateLegacyNote(string id, string content)
    {
        string relativePath = $"notes/{id}_legacy.md";
        string folder = Directory.CreateDirectory(Path.Combine(Paths.RootDirectory, "notes")).FullName;
        string note = Path.Combine(folder, Path.GetFileName(relativePath));
        File.WriteAllText(note, content);
        using var connection = Open(Paths.LibraryDatabase);
        using var update = connection.CreateCommand();
        update.CommandText = ReadSql("game-repository-update-note-path.sql");
        update.Parameters.AddWithValue("$id", id);
        update.Parameters.AddWithValue("$notes", relativePath);
        update.ExecuteNonQuery();
        return note;
    }

    [Fact]
    public void PresentationStoresOnlyFieldsTheEditorReplaced()
    {
        var repository = Initialize();
        var metadata = new ScrapedGame("ymgal", "42", "原始标题", Developer: "原开发商");
        string id = repository.AddScrapedGame(GameDraft.ForImport("原始标题", metadata, null, null), metadata);
        var original = repository.ReadForEdit(id);

        repository.Update(id, original, original with { Title = "改过的标题" },
            repository.ReadPresentation(id), new GamePresentation());

        using var json = JsonDocument.Parse(File.ReadAllText(MetadataPath(id)));
        var flags = json.RootElement.GetProperty("presentationReplacement");
        Assert.True(flags.GetProperty("title").GetBoolean());
        Assert.False(flags.GetProperty("developer").GetBoolean());
        var stored = repository.ReadPresentation(id);
        Assert.Equal("改过的标题", stored.Title);
        Assert.Null(stored.Developer);
        Assert.Equal("原开发商", repository.ReadForEdit(id).Developer);
    }

    [Fact]
    public void CharacterPortraitUsesPresentationOnlyWhenMetadataAllowsReplacement()
    {
        var repository = Initialize();
        var portrait = new Uri("https://cdn.ymgal.games/character.png");
        var metadata = new ScrapedGame("ymgal", "42", "角色页",
            Details: new ScrapedGameDetails(Characters: [new GameCharacter("甲", null, 1, Image: portrait)]));
        string id = repository.AddScrapedGame(new GameDraft(metadata.Title), metadata);

        string cached = Path.Combine(Paths.RootDirectory, "games", id, "cache", "portraits", "stored.png");
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, [1, 2, 3]);
        repository.SaveCharacterPortraitPaths(id, new Dictionary<Uri, string> { [portrait] = cached });
        Assert.Equal(cached, Assert.Single(repository.ReadScrapedDetails(id).Details!.Characters!).LocalImagePath);

        string custom = Path.Combine(_directory.FullName, "custom.png");
        File.WriteAllBytes(custom, [4, 5, 6]);
        var original = repository.ReadForEdit(id);
        repository.Update(id, original, original, repository.ReadPresentation(id),
            new GamePresentation(Characters:
                [new GameCharacter("甲", null, 1, LocalImagePath: custom, PresentationReplacement: true)]));

        var replaced = Assert.Single(repository.ReadScrapedDetails(id).Details!.Characters!);
        Assert.Equal("games/" + id + "/presentation/character-0.img",
            Path.GetRelativePath(Paths.RootDirectory, replaced.LocalImagePath!).Replace('\\', '/'));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(replaced.LocalImagePath!));

        // 关掉开关：读回 metadata 记录的路径，覆盖副本在清理队列里被删掉。
        repository.Update(id, original, original, repository.ReadPresentation(id),
            new GamePresentation(Characters: [new GameCharacter("甲", null, 1)]));
        Assert.Equal(cached, Assert.Single(repository.ReadScrapedDetails(id).Details!.Characters!).LocalImagePath);
        Assert.True(repository.CleanupDeferredBackdrops(id));
        Assert.False(File.Exists(Path.Combine(Paths.RootDirectory, "games", id, "presentation", "character-0.img")));
    }

    private IReadOnlyList<LibraryGame> ReadLibraryGames() => new LocalDatabases(Paths).ReadLibraryGames(CancellationToken.None);

    private string MetadataPath(string id) => Path.Combine(Paths.RootDirectory, "games", id, "metadata.json");

    private static object? Scalar(string path, string fixture)
    {
        using var connection = Open(path);
        return ExecuteScalar(connection, ReadSql(fixture));
    }

    private static string ReadSql(string fixture)
    {
        using var stream = typeof(GameRepositoryTests).Assembly.GetManifestResourceStream($"ArtifactVNManager.Tests.{fixture}")
            ?? throw new InvalidOperationException($"Missing test fixture: {fixture}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
