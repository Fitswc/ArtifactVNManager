using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class MixedScraperTests
{
    [Fact]
    public async Task SearchMergesDuplicateTitlesAndKeepsSecondaryTags()
    {
        using var http = new HttpClient(new RoutingHandler());
        var mixed = new MixedScraper(new VndbScraper(new VndbClient(http)), new YmgalScraper(http),
            new BangumiScraper(http));

        var result = await mixed.SearchAsync("Same Game", TestContext.Current.CancellationToken);

        var game = Assert.Single(result.Games);
        Assert.Equal("Same Game", game.Title);
        Assert.Equal("同名", game.ChineseTitle);
        Assert.Contains("RPG", game.Details?.Tags ?? []);
        Assert.Equal("mixed", game.SourceId);
        Assert.Matches("^(vndb|ymgal|bangumi):", game.Id);
    }

    [Fact]
    public async Task FailedSourceDoesNotDiscardOtherResults()
    {
        using var http = new HttpClient(new RoutingHandler(vndbStatus: HttpStatusCode.InternalServerError));
        var mixed = new MixedScraper(new VndbScraper(new VndbClient(http)), new YmgalScraper(http),
            new BangumiScraper(http));

        var result = await mixed.SearchAsync("Same Game", TestContext.Current.CancellationToken);

        Assert.NotEmpty(result.Games);
    }

    [Fact]
    public async Task DetailsMergeCharactersAcrossSourcesInPriorityOrder()
    {
        using var http = new HttpClient(new CharacterRoutingHandler());
        var mixed = new MixedScraper(new VndbScraper(new VndbClient(http)), new YmgalScraper(http),
            new BangumiScraper(http));
        var game = new ScrapedGame("mixed", "ymgal:1", "Same Game",
            Details: new ScrapedGameDetails(YmgalId: "1", BangumiId: "9", VndbId: "v1"));

        var details = await mixed.ReadDetailsAsync(game, TestContext.Current.CancellationToken);

        var characters = details.Details!.Characters!;
        Assert.Equal(3, characters.Length);
        Assert.Equal("主角", characters[0].Name);
        Assert.Equal("配角", characters[1].Name);
        Assert.Equal("声优", characters[1].VoiceActor);
        Assert.Equal("主人公", characters[2].Name);
    }

    private sealed class RoutingHandler(HttpStatusCode vndbStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            string host = request.RequestUri.Host;
            if (host == "api.vndb.org")
                return Reply(vndbStatus, """
                    {"results":[{"id":"v1","title":"Same Game","alttitle":null,
                    "titles":[{"lang":"ja","title":"同名","main":true}],"developers":[],
                    "released":"2020","rating":80,"description":"d","image":null,"tags":[],
                    "length_minutes":null,"extlinks":[]}],"more":false}
                    """);
            if (host == "www.ymgal.games")
                return path.Contains("oauth/token", StringComparison.Ordinal)
                    ? Reply(HttpStatusCode.OK, """{"access_token":"t"}""")
                    : Reply(HttpStatusCode.OK, """
                        {"success":true,"code":0,"data":{"result":[{"id":1,"name":"Same Game",
                        "chineseName":"同名","orgName":"Studio","releaseDate":"2020","score":"8",
                        "mainImg":null}],"hasNext":false}}
                        """);
            if (host == "api.bgm.tv")
            {
                string body = await request.Content!.ReadAsStringAsync(cancellationToken);
                return path.Contains("search/subjects", StringComparison.Ordinal)
                    ? Reply(HttpStatusCode.OK, """
                        {"data":[{"id":9,"type":4,"name":"Same Game","name_cn":"同名","date":"2020",
                        "summary":"s","rating":{"score":8},"images":{},"infobox":[],
                        "tags":[{"name":"RPG"}],"meta_tags":[]}],"total":1}
                        """)
                    : Reply(HttpStatusCode.OK, "[]");
            }

            return Reply(HttpStatusCode.NotFound, "{}");
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class CharacterRoutingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            string host = request.RequestUri.Host;
            if (host == "www.ymgal.games")
                return path.Contains("oauth/token", StringComparison.Ordinal)
                    ? Reply("""{"access_token":"t"}""")
                    : Reply("""
                        {"success":true,"code":0,"data":{"game":{"gid":1,"introduction":"简介",
                        "mainImg":null,"chineseName":"同名","score":"8","typeDesc":"",
                        "characters":[{"cid":11,"cvId":null,"characterPosition":1}],"staff":[]},
                        "cidMapping":{"11":{"name":"主角","mainImg":null}},"pidMapping":{}}}
                        """);
            if (host == "api.bgm.tv")
                return Reply("""
                    [{"id":21,"name":"配角","relation":"","images":{},
                    "actors":[{"id":31,"name":"声优","images":{}}]}]
                    """);
            if (host == "api.vndb.org")
                return Reply("""
                    {"results":[{"id":"c41","name":"Hero","original":"主人公",
                    "image":{"url":"https://t.vndb.org/x.jpg","thumbnail":"https://t.vndb.org/t.jpg"}}]}
                    """);

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Reply(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
