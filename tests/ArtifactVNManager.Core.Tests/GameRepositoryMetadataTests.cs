using System;
using System.IO;
using System.Linq;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class GameRepositoryMetadataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-meta-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;
    private readonly GameRepository _repository;

    public GameRepositoryMetadataTests()
    {
        _paths = new AppDataPaths(_root);
        new LocalDatabases(_paths).InitializeLibrary();
        _repository = new GameRepository(_paths);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ScrapedMetadataRoundTripsThroughRepository()
    {
        var metadata = new ScrapedGame("vndb", "v1", "标题", "Original", "译名",
            "Studio", "2020-04-24", 8.0, "简介正文",
            Details: new ScrapedGameDetails(Tags: ["RPG"], VndbId: "v1", LengthMinutes: 120));

        string id = _repository.AddScrapedGame(new GameDraft("标题"), metadata);

        var (description, details) = _repository.ReadScrapedDetails(id);
        Assert.Equal("简介正文", description);
        Assert.NotNull(details);
        Assert.Equal("v1", details.VndbId);
        Assert.Equal(["RPG"], details.Tags);
        Assert.Equal(120, details.LengthMinutes);
    }

    [Fact]
    public void VndbPlayStateOnlyAppliesToMatchingVndbId()
    {
        var metadata = new ScrapedGame("vndb", "v1", "同步游戏", Details: new ScrapedGameDetails(VndbId: "v1"));
        string id = _repository.AddScrapedGame(new GameDraft("同步游戏"), metadata);

        Assert.Throws<InvalidOperationException>(() =>
            _repository.ApplyVndbPlayState(id, "other", new VndbPlayState("completed", 9)));
        Assert.Equal("want_to_play", Status(id));

        _repository.ApplyVndbPlayState(id, "v1", new VndbPlayState("completed", 9));
        Assert.Equal("completed", Status(id));
        Assert.Equal(9, Rating(id));
    }

    private string Status(string id) =>
        Assert.Single(new LocalDatabases(_paths).ReadLibraryGames(TestContext.Current.CancellationToken),
            candidate => candidate.Id == id).Status;

    private double? Rating(string id) =>
        Assert.Single(new LocalDatabases(_paths).ReadLibraryGames(TestContext.Current.CancellationToken),
            candidate => candidate.Id == id).Rating;

    [Fact]
    public void PlayStatusIsValidatedAndPersisted()
    {
        string id = _repository.Add(new GameDraft("状态测试"));

        _repository.SetPlayStatus(id, "completed");

        var game = Assert.Single(new LocalDatabases(_paths).ReadLibraryGames(TestContext.Current.CancellationToken),
            candidate => candidate.Id == id);
        Assert.Equal("completed", game.Status);
        Assert.ThrowsAny<ArgumentException>(() => _repository.SetPlayStatus(id, "bogus"));
    }

    [Fact]
    public void RemovedGameDisappearsFromLibrary()
    {
        string id = _repository.Add(new GameDraft("待删除"));

        var deferred = _repository.Remove(id);

        Assert.Empty(deferred);
        Assert.DoesNotContain(new LocalDatabases(_paths).ReadLibraryGames(TestContext.Current.CancellationToken),
            candidate => candidate.Id == id);
    }
}
