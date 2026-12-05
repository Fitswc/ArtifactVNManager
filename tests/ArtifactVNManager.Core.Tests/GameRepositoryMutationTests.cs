using System;
using System.IO;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class GameRepositoryMutationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-mutate-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;
    private readonly GameRepository _repository;

    public GameRepositoryMutationTests()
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
    public void UpdateWritesChangedDraft()
    {
        string id = _repository.Add(new GameDraft("旧标题"));
        GameDraft original = _repository.ReadForEdit(id);
        var draft = original with { Title = "新标题", Developer = "New Studio" };

        _repository.Update(id, original, draft);

        GameDraft read = _repository.ReadForEdit(id);
        Assert.Equal("新标题", read.Title);
        Assert.Equal("New Studio", read.Developer);
    }

    [Fact]
    public void UpdateWithStaleOriginalIsRejected()
    {
        string id = _repository.Add(new GameDraft("标题"));
        GameDraft original = _repository.ReadForEdit(id);
        _repository.Update(id, original, original with { Title = "已改" });

        Assert.Throws<InvalidOperationException>(() =>
            _repository.Update(id, original, original with { Title = "再次修改" }));
    }

    [Fact]
    public void ApplyScrapedMetadataReplacesDescriptionAndIds()
    {
        string id = _repository.Add(new GameDraft("条目"));
        var metadata = new ScrapedGame("vndb", "v42", "新标题", Description: "新简介",
            Details: new ScrapedGameDetails(Tags: ["A"], VndbId: "v42"));

        _repository.ApplyScrapedMetadata(id, metadata, cover: null);

        var (description, details) = _repository.ReadScrapedDetails(id);
        Assert.Equal("新简介", description);
        Assert.Equal("v42", details?.VndbId);
        Assert.Equal(["A"], details?.Tags);
    }

    [Fact]
    public void OpeningVideoIsCopiedIntoGameDirectory()
    {
        string id = _repository.Add(new GameDraft("开场视频"));
        string source = Path.Combine(_root, "source.mp4");
        File.WriteAllBytes(source, [1, 2, 3]);

        Assert.True(_repository.TryStoreOpeningVideo(id, source));

        string? stored = _repository.FindOpeningVideo(id);
        Assert.NotNull(stored);
        Assert.True(File.Exists(stored));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(stored));
    }
}
