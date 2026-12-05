using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class VndbSearchTests
{
    private const string Page = """
        {"results":[{"id":"v123","title":"Test VN","alttitle":null,
        "titles":[{"lang":"ja","title":"テスト","main":true}],
        "developers":[{"name":"Studio"}],"released":"2020-04-24","rating":80,
        "description":"desc","image":null,"tags":[],"length_minutes":120,"extlinks":[]}],"more":false}
        """;

    [Fact]
    public async Task SearchMapsVndbEntryFields()
    {
        using var http = new HttpClient(new JsonHandler(_ => Page));
        var client = new VndbClient(http);

        var result = await client.SearchAsync("test", TestContext.Current.CancellationToken);

        var game = Assert.Single(result.Games);
        Assert.Equal("v123", game.Id);
        Assert.Equal("Test VN", game.Title);
        Assert.Equal("テスト", game.OriginalTitle);
        Assert.Equal("Studio", game.Developer);
        Assert.Equal("2020-04-24", game.ReleaseDate);
        Assert.Equal(8.0, game.Rating);
        Assert.Equal(120, game.Details?.LengthMinutes);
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
