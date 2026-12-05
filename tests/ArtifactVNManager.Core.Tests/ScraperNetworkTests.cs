using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class ScraperNetworkTests
{
    [Fact]
    public async Task BangumiSearchMapsSubjectFields()
    {
        const string json = """
            {"data":[{"id":7,"type":4,"name":"Test VN","name_cn":"测试游戏","date":"2020-04-24",
            "summary":"简介","rating":{"score":8.5},
            "images":{"large":"https://lain.bgm.tv/pic/cover/l/x.jpg"},"infobox":[],
            "tags":[{"name":"RPG"}],"meta_tags":[]}],"total":1}
            """;
        using var http = new HttpClient(new JsonHandler(_ => json));
        var scraper = new BangumiScraper(http);

        var result = await scraper.SearchAsync("test", TestContext.Current.CancellationToken);

        var game = Assert.Single(result.Games);
        Assert.Equal("7", game.Id);
        Assert.Equal("Test VN", game.Title);
        Assert.Equal("测试游戏", game.ChineseTitle);
        Assert.Equal("2020-04-24", game.ReleaseDate);
        Assert.Equal(8.5, game.Rating);
        Assert.Equal(["RPG"], game.Details?.Tags);
        Assert.False(result.More);
    }

    [Fact]
    public async Task YmgalSearchRequestsTokenThenMapsEntries()
    {
        using var http = new HttpClient(new JsonHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/oauth/token" => """{"access_token":"token-value"}""",
            _ => """
                {"success":true,"code":0,"data":{"result":[{"id":123,"name":"Test VN","chineseName":"测试游戏",
                "orgName":"Studio","releaseDate":"2020-04-24","score":"8.5",
                "mainImg":"https://cdn.ymgal.games/x.jpg"}],"hasNext":false}}
                """
        }));
        var scraper = new YmgalScraper(http);

        var result = await scraper.SearchAsync("test", TestContext.Current.CancellationToken);

        var game = Assert.Single(result.Games);
        Assert.Equal("123", game.Id);
        Assert.Equal("Test VN", game.Title);
        Assert.Equal("测试游戏", game.ChineseTitle);
        Assert.Equal("Studio", game.Developer);
        Assert.Equal(8.5, game.Rating);
        Assert.NotNull(game.CoverThumbnail);
        Assert.False(result.More);
    }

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
