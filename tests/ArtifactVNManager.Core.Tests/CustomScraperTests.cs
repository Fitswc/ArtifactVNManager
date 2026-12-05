using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class CustomScraperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-custom-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;

    public CustomScraperTests() => _paths = new AppDataPaths(_root);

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
    public async Task CustomSourceMapsConfiguredFields()
    {
        var config = await CreateConfigAsync();
        string? requested = null;
        using var http = new HttpClient(new JsonHandler(request =>
        {
            requested = request.RequestUri!.ToString();
            return """
                {"results":[{"id":"a1","title":"Game","originalTitle":"Original",
                "releaseDate":"2021","rating":7.5,"tags":["RPG"]}]}
                """;
        }));
        var manager = CreateManager(config, http);

        var sources = await manager.GetSourcesAsync(TestContext.Current.CancellationToken);
        var custom = Assert.Single(sources, source => source.Id == "custom1");
        var result = await custom.SearchAsync("测试 游戏", TestContext.Current.CancellationToken);

        var game = Assert.Single(result.Games);
        Assert.Equal("a1", game.Id);
        Assert.Equal("Game", game.Title);
        Assert.Equal("Original", game.OriginalTitle);
        Assert.Equal(2021, GameReleaseDateYear(game.ReleaseDate));
        Assert.Equal(7.5, game.Rating);
        Assert.Equal(["RPG"], game.Details?.Tags);
        Assert.Contains("q=测试 游戏", requested);
        Assert.False(result.More);
    }

    [Fact]
    public async Task MoreThanThirtyResultsReportsTruncation()
    {
        var config = await CreateConfigAsync();
        string items = string.Join(',', Enumerable.Range(0, 31)
            .Select(index => $$"""{"id":"a{{index}}","title":"Game {{index}}"}"""));
        using var http = new HttpClient(new JsonHandler(_ => $$"""{"results":[{{items}}]}"""));
        var manager = CreateManager(config, http);
        var sources = await manager.GetSourcesAsync(TestContext.Current.CancellationToken);
        var custom = Assert.Single(sources, source => source.Id == "custom1");

        var result = await custom.SearchAsync("x", TestContext.Current.CancellationToken);

        Assert.Equal(30, result.Games.Count);
        Assert.True(result.More);
    }

    private static int? GameReleaseDateYear(string? value) =>
        ArtifactVNManager.Core.Library.GameReleaseDate.GetYear(value);

    private async Task<JsonConfigStore> CreateConfigAsync()
    {
        var config = new JsonConfigStore(_paths);
        await config.InitializeAsync(TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(config.ScrapersPath, """
            {"sources":[{"id":"custom1","name":"自定义","enabled":true,"priority":1,
            "searchUrl":"https://example.com/search?q={query}","resultsPath":"results",
            "fields":{"id":"id","title":"title","originalTitle":"originalTitle",
            "releaseDate":"releaseDate","rating":"rating","tags":"tags"}}]}
            """, TestContext.Current.CancellationToken);
        return config;
    }

    private static ScraperManager CreateManager(JsonConfigStore config, HttpClient http) =>
        new(config, new VndbScraper(new VndbClient(http)), new BangumiScraper(http), new YmgalScraper(http), http);

    private sealed class JsonHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
            });
    }
}
