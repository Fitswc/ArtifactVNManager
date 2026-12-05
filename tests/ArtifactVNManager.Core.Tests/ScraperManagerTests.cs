using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class ScraperManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-sources-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;
    private readonly JsonConfigStore _config;

    public ScraperManagerTests()
    {
        _paths = new AppDataPaths(_root);
        _config = new JsonConfigStore(_paths);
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
    public async Task DefaultSourcesStartWithMixedAndContainBuiltIns()
    {
        await _config.InitializeAsync(TestContext.Current.CancellationToken);
        var manager = new ScraperManager(_config, new VndbScraper(new VndbClient()), new BangumiScraper(), new YmgalScraper());

        var sources = await manager.GetSourcesAsync(TestContext.Current.CancellationToken);
        string[] ids = [.. sources.Select(source => source.Id)];

        Assert.Equal("mixed", ids[0]);
        Assert.Contains("vndb", ids);
        Assert.Contains("bangumi", ids);
        Assert.Contains("ymgal", ids);
    }

    [Fact]
    public async Task CustomSourceIsOrderedByPriority()
    {
        await _config.InitializeAsync(TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(_config.ScrapersPath, """
            {"sources":[{"id":"custom1","name":"自定义","enabled":true,"priority":5,
            "searchUrl":"https://example.com/search?q={query}","resultsPath":"results",
            "fields":{"id":"id","title":"title"}}]}
            """, TestContext.Current.CancellationToken);
        var manager = new ScraperManager(_config, new VndbScraper(new VndbClient()), new BangumiScraper(), new YmgalScraper());

        var sources = await manager.GetSourcesAsync(TestContext.Current.CancellationToken);
        string[] ids = [.. sources.Select(source => source.Id)];

        Assert.Equal(["mixed", "vndb", "custom1", "bangumi", "ymgal"], ids);
    }

    [Theory]
    [InlineData("""{"sources":[{"id":"dup","name":"A"},{"id":"dup","name":"B"}]}""")]
    [InlineData("""{"sources":[{"id":"Bad Id","name":"A"}]}""")]
    public async Task InvalidSourceIdsAreRejected(string scrapers)
    {
        await _config.InitializeAsync(TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(_config.ScrapersPath, scrapers, TestContext.Current.CancellationToken);
        var manager = new ScraperManager(_config, new VndbScraper(new VndbClient()), new BangumiScraper(), new YmgalScraper());

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            manager.GetSourcesAsync(TestContext.Current.CancellationToken));
    }
}
