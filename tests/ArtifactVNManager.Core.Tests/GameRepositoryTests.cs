using System;
using System.IO;
using System.Linq;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class GameRepositoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-repo-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;
    private readonly GameRepository _repository;

    public GameRepositoryTests()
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
    public void AddedGameCanBeReadBackAndSurvivesNewRepositoryInstance()
    {
        string id = _repository.Add(new GameDraft("测试游戏", Developer: "Studio"));

        GameDraft read = _repository.ReadForEdit(id);
        Assert.Equal("测试游戏", read.Title);
        Assert.Equal("Studio", read.Developer);

        var reopened = new GameRepository(_paths);
        Assert.Equal("测试游戏", reopened.ReadForEdit(id).Title);
    }

    [Fact]
    public void DuplicateTitleIsRejected()
    {
        _repository.Add(new GameDraft("重复作品"));

        var error = Assert.Throws<InvalidOperationException>(() => _repository.Add(new GameDraft("重复作品")));

        Assert.Contains("已在游戏库中", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryListKeepsGamesWithoutLocalFiles()
    {
        string id = _repository.Add(new GameDraft("纯记录游戏"));

        var games = new LocalDatabases(_paths).ReadLibraryGames(TestContext.Current.CancellationToken);

        var game = Assert.Single(games, candidate => candidate.Id == id);
        Assert.Equal("纯记录游戏", game.Title);
        Assert.Null(game.InstallDirectory);
        Assert.Equal("not_installed", game.LocalStatus);
    }
}
