using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class MetadataScraperTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArtifactVNManager-Scrapers-");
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

    [Theory]
    [InlineData("https://outside.example/cover.jpg")]
    [InlineData("https://lain.bgm.tv/img/no_icon_subject.png")]
    public async Task BangumiCoverEndpointDoesNotFetchUnknownHostsOrTheDefaultCover(string target)
    {
        var cover = new Uri("https://api.bgm.tv/v0/subjects/13/image?type=large");
        using var client = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.Equal(cover, request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri(target) }
            });
        }));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new BangumiScraper(client).DownloadImageAsync(cover, true, Cancellation));
        Assert.Equal(HttpStatusCode.Found, error.StatusCode);
    }

    [Fact]
    public async Task YmgalUsesSearchAndSelectedArchiveWithOneTokenAndDownloadsTheCoverSeparately()
    {
        const string gameId = "9007199254740993";
        var cover = new Uri("https://cdn.ymgal.games/archive/main/cover.webp");
        string? previousPath = null;
        using var client = new HttpClient(new StubHandler((request, _) =>
        {
            var address = request.RequestUri!;
            Assert.Equal(HttpMethod.Get, request.Method);
            string? previous = previousPath;
            previousPath = address.AbsolutePath;
            if (address.AbsolutePath == "/oauth/token")
            {
                Assert.Null(previous);
                Assert.Contains("scope=public", address.Query);
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(Json("""{"access_token":"public-token"}"""));
            }
            if (address == cover)
            {
                Assert.Equal("/open/archive", previous);
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
            }

            Assert.Equal("https://www.ymgal.games", address.GetLeftPart(UriPartial.Authority));
            Assert.Equal("Bearer public-token", request.Headers.Authorization?.ToString());
            Assert.Equal("1", Assert.Single(request.Headers.GetValues("version")));
            Assert.Contains("application/json", request.Headers.Accept.ToString());
            if (address.AbsolutePath == "/open/archive")
            {
                Assert.Equal("/open/archive/search-game", previous);
                Assert.Equal($"?gid={gameId}", address.Query);
                return Task.FromResult(Json($$$$"""{"success":true,"code":0,"data":{"game":{"gid":"{{{{gameId}}}}","introduction":" 游戏简介 "}}}"""));
            }

            Assert.Equal("/oauth/token", previous);
            Assert.Equal("/open/archive/search-game", address.AbsolutePath);
            Assert.Equal("?mode=list&pageNum=1&pageSize=20&keyword=%E5%88%AB%E5%90%8D%26x", address.Query);
            return Task.FromResult(Json($$$"""
                                           {"success":true,"code":0,"data":{"hasNext":true,"result":[
                                             {"id":"{{{gameId}}}","name":"Original","chineseName":" 中文名 ","orgName":"Studio","releaseDate":"2024-05",
                                              "score":"8.5","mainImg":"{{{cover.AbsoluteUri}}}"},
                                             {"id":512,"name":"No cover","score":"0","mainImg":"https://elsewhere.example/cover.jpg"},
                                             null
                                           ]}}
                                           """));
        }));

        var scraper = new YmgalScraper(client);
        var result = await scraper.SearchAsync(" 别名&x ", Cancellation);
        Assert.True(result.More);
        Assert.Equal(2, result.Games.Count);
        var game = result.Games[0];
        Assert.Equal(new ScrapedGame("ymgal", gameId, "Original", "Original", "中文名", "Studio",
            "2024-05", 8.5, CoverThumbnail: cover, CoverOriginal: cover), game);
        Assert.Null(result.Games[1].Rating);
        Assert.Null(result.Games[1].CoverOriginal);
        Assert.Equal(game with { Description = "游戏简介" }, (await scraper.ReadDetailsAsync(game, Cancellation)) with { Details = null });
        Assert.Equal(new byte[] { 1, 2, 3 }, await scraper.DownloadImageAsync(cover, true, Cancellation));
        Assert.Throws<ArgumentException>(() => { _ = scraper.DownloadImageAsync(new Uri("https://elsewhere.example/cover.jpg"), true, Cancellation); });
    }

    [Theory]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    [InlineData(true, HttpStatusCode.Unauthorized)]
    public async Task YmgalRenewsOnceAfterAnUnauthorizedResponseAndReportsTheFinalError(bool rejectNewToken,
        HttpStatusCode status)
    {
        int authorizations = 0;
        int searches = 0;
        using var client = new HttpClient(new StubHandler((request, _) =>
        {
            if (request.RequestUri?.AbsolutePath == "/oauth/token")
                return Task.FromResult(Json($$"""{"access_token":"token-{{++authorizations}}"}"""));

            Assert.Equal($"token-{++searches}", request.Headers.Authorization?.Parameter);
            return Task.FromResult(searches == 1 || rejectNewToken
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json("""{"success":false,"code":429,"msg":"请求过多"}"""));
        }));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new YmgalScraper(client).SearchAsync("Novel", Cancellation));
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(2, authorizations);
        Assert.Equal(2, searches);
    }

    [Fact]
    public async Task MixedSearchMergesUniqueNamesAndKeepsAmbiguousVersionsSeparate()
    {
        using var client = new HttpClient(new StubHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/kana/vn" => Json(
                """{"results":[{"id":"v17","title":"Novel","rating":90,"released":"2025-02-01","length_minutes":600,"developers":[{"name":"Studio"}],"tags":[{"name":"Drama","spoiler":0},{"name":"Twist","spoiler":2}],"image":{"url":"https://t.vndb.org/cover.jpg"}},{"id":"v38","title":"Twin"},{"id":"v39","title":"Twin"}]}"""),
            "/v0/search/subjects" => Json(
                """{"total":2,"data":[{"id":13,"type":4,"name":"Novel","rating":{"score":7},"tags":[{"name":"剧情"},{"name":"泣きゲー"}],"meta_tags":["剧情","ADV"],"images":{"large":"https://lain.bgm.tv/cover.jpg"}},{"id":34,"type":4,"name":"Twin"}]}"""),
            "/oauth/token" => Json("""{"access_token":"public-token"}"""),
            "/open/archive/search-game" => Json("""{"success":true,"data":{"result":[{"id":31147,"name":"Ｎｏｖｅｌ","chineseName":"小说","score":"6"}]}}"""),
            "/open/archive" => Json(
                """{"success":true,"data":{"game":{"gid":31147,"introduction":"中文简介","typeDesc":"恋爱ADV","characters":[{"cid":1,"cvId":2}],"staff":[{"pid":2,"jobName":"声优"}]},"cidMapping":{"1":{"name":"角色甲"}},"pidMapping":{"2":{"name":"声优甲"}}}}"""),
            "/catalog" => Json("""[{"id":"novel","title":"Novel","tags":["校园","Drama"]}]"""),
            _ => throw new InvalidOperationException(request.RequestUri.AbsoluteUri)
        })));
        var config = new JsonConfigStore(new AppDataPaths(_directory.FullName));
        await config.InitializeAsync(Cancellation);
        await File.WriteAllTextAsync(config.ScrapersPath,
            """{"sources":[{"id":"catalog","name":"Catalog","searchUrl":"https://catalog.example/catalog?q={query}"}]}""", Cancellation);
        var manager = new ScraperManager(config, new VndbScraper(new VndbClient(client)), new BangumiScraper(client),
            new YmgalScraper(client), client);
        var scraper = Assert.IsType<MixedScraper>((await manager.GetSourcesAsync(Cancellation))[0]);
        var result = await scraper.SearchAsync("Novel", Cancellation);
        Assert.Equal(4, result.Games.Count);
        var game = await scraper.ReadDetailsAsync(result.Games[0], Cancellation);
        Assert.Equal("小说", game.ChineseTitle);
        Assert.Equal("Novel", game.OriginalTitle);
        Assert.Equal("中文简介", game.Description);
        Assert.Equal("Studio", game.Developer);
        Assert.Equal("2025-02-01", game.ReleaseDate);
        Assert.Equal("v17", game.VndbId);
        Assert.Equal(8, game.Rating);
        Assert.Equal(6, game.Details!.YmgalRating);
        Assert.Equal(600, game.Details.LengthMinutes);
        Assert.Equal(new[] { "剧情", "校园", "恋爱ADV", "泣きゲー", "ADV", "Drama" }, game.Details.Tags);
        Assert.Equal(new GameCharacter("角色甲", "声优甲", 1, 2), Assert.Single(game.Details.Characters!));
        Assert.Equal("声优甲", Assert.Single(game.Details.VoiceStaff!));
        Assert.Equal("t.vndb.org", game.CoverOriginal!.IdnHost);
        Assert.Equal("lain.bgm.tv", game.Details.AlternateCoverOriginal!.IdnHost);
    }

    [Fact]
    public async Task SourceConfigurationOrdersBuiltInsAndCustomSourcesAndReloads()
    {
        var config = new JsonConfigStore(new AppDataPaths(_directory.FullName));
        await config.InitializeAsync(Cancellation);
        await File.WriteAllTextAsync(config.ScrapersPath, "{}", Cancellation);
        var manager = new ScraperManager(config, new VndbScraper(new VndbClient()), new BangumiScraper(), new YmgalScraper());
        Assert.Equal(new[] { "mixed", "vndb", "bangumi", "ymgal" }, (await manager.GetSourcesAsync(Cancellation)).Select(s => s.Id));

        await File.WriteAllTextAsync(config.ScrapersPath, """
                                                          {"sources":[{"id":"vndb","enabled":false},{"id":"bangumi","priority":10},{"id":"ymgal","priority":-5},
                                                            {"id":"catalog","name":"My catalog","priority":-1,"searchUrl":"https://catalog.example/?q={query}"}]}
                                                          """, Cancellation);
        Assert.Equal(new[] { "mixed", "ymgal", "catalog", "bangumi" }, (await manager.GetSourcesAsync(Cancellation)).Select(s => s.Id));

        await File.WriteAllTextAsync(config.ScrapersPath, """{"sources":[{"id":"ymgal","enabled":false}]}""", Cancellation);
        Assert.Equal(new[] { "mixed", "vndb", "bangumi" }, (await manager.GetSourcesAsync(Cancellation)).Select(s => s.Id));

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
        var manager = new ScraperManager(config, new VndbScraper(new VndbClient()), new BangumiScraper(), new YmgalScraper(), client);
        var scraper = (await manager.GetSourcesAsync(Cancellation)).Single(source => source.Id == "catalog");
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
