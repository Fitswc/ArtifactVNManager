using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Library;
using GalManager.Infrastructure.Data;
using GalManager.Infrastructure.Metadata;
using Xunit;

namespace GalManager.Core.Tests;

public sealed class MetadataScraperTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("GalManager-Scrapers-");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("[{\"id\":1}]", "playing")]
    [InlineData("[{\"id\":2},{\"id\":5}]", "completed")]
    [InlineData("[{\"id\":3}]", "on_hold")]
    [InlineData("[{\"id\":4}]", "dropped")]
    [InlineData("[{\"id\":5},{\"id\":7}]", "want_to_play")]
    [InlineData("[{\"id\":26}]", null)]
    [InlineData("[{\"id\":1},{\"id\":2}]", null)]
    public async Task VndbDownloadsOnlyTheRequestedPlayState(string labels, string? expectedStatus)
    {
        using var client = new HttpClient(new StubHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(new Uri("https://api.vndb.org/kana/ulist"), request.RequestUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("token", request.Headers.Authorization?.Scheme);
            Assert.Equal("example-token", request.Headers.Authorization?.Parameter);

            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var query = json.RootElement;
            Assert.Equal("vote,labels.id", query.GetProperty("fields").GetString());
            Assert.Equal("v17", query.GetProperty("filters")[2].GetString());
            return Json($$"""{"results":[{"id":"v99","vote":90},{"id":"v17","vote":74,"labels":{{labels}}}]}""");
        }));
        var source = new VndbScraper(new VndbClient(client));

        Assert.Equal(new VndbPlayState(expectedStatus, 7.4),
            await source.ReadPlayStateAsync("v17", "example-token", Cancellation));
    }

    [Fact]
    public async Task VndbEmptyListAndAuthorizationFailureLeaveNoStateToApply()
    {
        using var emptyClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(Json("""{"results":[]}"""))));
        Assert.Null(await new VndbClient(emptyClient).ReadPlayStateAsync("v17", "example-token", Cancellation));

        using var rejectedClient = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new VndbClient(rejectedClient).ReadPlayStateAsync("v17", "example-token", Cancellation));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.DoesNotContain("example-token", error.Message);
    }

    [Fact]
    public async Task BangumiMapsGameResultsAndUsesOnlyTheGameSubjectType()
    {
        using var client = new HttpClient(new StubHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(new Uri("https://api.bgm.tv/v0/search/subjects?limit=30"), request.RequestUri);
            Assert.Null(request.Headers.Authorization);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal("Clannad", body.RootElement.GetProperty("keyword").GetString());
            Assert.Equal(4, body.RootElement.GetProperty("filter").GetProperty("type")[0].GetInt32());

            return Json("""
                {"total":3,"data":[
                  {"id":13,"type":4,"name":"CLANNAD","name_cn":"团子大家族","date":"2004-04-28",
                   "infobox":[{"key":"开发","value":[{"v":"Key"},{"v":"Key"}]}],"summary":"简介",
                   "rating":{"score":8.8},"images":{"common":"https://lain.bgm.tv/cover.jpg",
                   "large":"https://elsewhere.example/cover.jpg"}},
                  {"id":999,"type":2,"name":"动画"}
                ]}
                """);
        }));
        var result = await new BangumiScraper(client).SearchAsync(" Clannad ", Cancellation);

        Assert.True(result.More);
        var game = Assert.Single(result.Games);
        Assert.Equal(new ScrapedGame("bangumi", "13", "CLANNAD", "CLANNAD", "团子大家族", "Key",
            "2004-04-28", 8.8, "简介", new Uri("https://lain.bgm.tv/cover.jpg")), game);
    }

    [Fact]
    public async Task SourceConfigurationOrdersBuiltInsAndCustomSourcesAndReloads()
    {
        var config = new JsonConfigStore(new AppDataPaths(_directory.FullName));
        await config.InitializeAsync(Cancellation);
        await File.WriteAllTextAsync(config.ScrapersPath, "{}", Cancellation);
        var manager = new ScraperManager(config, new VndbScraper(new VndbClient()), new BangumiScraper());
        Assert.Equal(new[] { "vndb", "bangumi" }, (await manager.GetSourcesAsync(Cancellation)).Select(s => s.Id));

        await File.WriteAllTextAsync(config.ScrapersPath, """
            {"sources":[{"id":"vndb","enabled":false},{"id":"bangumi","priority":10},
              {"id":"catalog","name":"My catalog","priority":-1,"searchUrl":"https://catalog.example/?q={query}"}]}
            """, Cancellation);
        Assert.Equal(new[] { "catalog", "bangumi" }, (await manager.GetSourcesAsync(Cancellation)).Select(s => s.Id));

        await File.WriteAllTextAsync(config.ScrapersPath, """{"sources":[{"id":"vndb"},{"id":"vndb"}]}""", Cancellation);
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.GetSourcesAsync(Cancellation));
    }

    [Fact]
    public async Task CustomHttpEncodesTheTitleAndMapsNestedFieldsAndSameOriginArtwork()
    {
        using var client = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("?q=%E7%AD%89%26page%3D2", request.RequestUri?.Query);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(Json("""
                {"payload":{"games":[
                   {"code":10,"labels":{"name":"等"},"rating":"7.3","images":{
                    "thumb":"/covers/10.jpg","full":"https://elsewhere.example/10.jpg"}},
                   {"code":2,"labels":{"name":null}}
                 ]}}
                """));
        }));
        var config = new JsonConfigStore(new AppDataPaths(_directory.FullName));
        await config.InitializeAsync(Cancellation);
        await File.WriteAllTextAsync(config.ScrapersPath, """
            {"sources":[{"id":"catalog","name":"Catalog","priority":-1,"searchUrl":"https://catalog.example/search?q={query}",
              "resultsPath":"payload.games","fields":{"id":"code","title":"labels.name",
              "coverThumbnail":"images.thumb","coverOriginal":"images.full"}}]}
            """, Cancellation);
        var manager = new ScraperManager(config, new VndbScraper(new VndbClient()), new BangumiScraper(), client);
        var scraper = (await manager.GetSourcesAsync(Cancellation))[0];
        var game = Assert.Single((await scraper.SearchAsync("等&page=2", Cancellation)).Games);
        Assert.Equal(new ScrapedGame("catalog", "10", "等", Rating: 7.3,
            CoverThumbnail: new Uri("https://catalog.example/covers/10.jpg")), game);
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
