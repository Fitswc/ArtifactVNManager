using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Infrastructure.Metadata;
using Xunit;

namespace GalManager.Core.Tests;

public sealed class VndbClientTests
{
    [Fact]
    public async Task SearchesTitlesAndMapsVndbMetadata()
    {
        using var http = new HttpClient(new TestHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.vndb.org/kana/vn", request.RequestUri?.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var filters = json.RootElement.GetProperty("filters");
            Assert.Equal("search", filters[0].GetString());
            Assert.Equal("=", filters[1].GetString());
            Assert.Equal("虚构游戏", filters[2].GetString());
            Assert.Equal("searchrank", json.RootElement.GetProperty("sort").GetString());
            Assert.Contains("image.thumbnail", json.RootElement.GetProperty("fields").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"more":true,"results":[
                      {"id":"v123","title":"Fictional Title","alttitle":"別名","released":"2004-02",
                       "developers":[{"name":"Studio"},{"name":"Studio"}],"rating":87.1,"description":"游戏简介",
                       "image":{"thumbnail":"https://t.vndb.org/cv.t/23/123.jpg"},
                       "titles":[{"lang":"ja","title":"原題","main":true},{"lang":"zh-Hans","title":"虚构游戏","main":false}]},
                      {"id":"v456","title":"Unknown date","released":"TBA","rating":null,
                       "image":{"thumbnail":"https://example.com/untrusted.jpg"}},
                      {"id":"invalid","title":"Ignored"}
                    ]}
                    """)
            };
        }));
        var result = await new VndbClient(http).SearchAsync("  虚构游戏  ", CancellationToken.None);

        Assert.True(result.More);
        Assert.Equal(2, result.Games.Count);
        var game = result.Games[0];
        Assert.Equal("v123", game.Id);
        Assert.Equal("原題", game.OriginalTitle);
        Assert.Equal("虚构游戏", game.ChineseTitle);
        Assert.Equal("Studio", game.Developer);
        Assert.Equal("2004-02", game.ReleaseDate);
        Assert.Equal(8.71, game.Rating!.Value, precision: 2);
        Assert.Equal("游戏简介", game.Description);
        Assert.Equal(new Uri("https://t.vndb.org/cv.t/23/123.jpg"), game.CoverThumbnail);
        Assert.Null(result.Games[1].CoverThumbnail);
        Assert.Null(result.Games[1].ReleaseDate);
        Assert.Null(result.Games[1].Rating);
    }

    [Fact]
    public async Task RateLimitIsExposedWithoutRetrying()
    {
        int requests = 0;
        using var http = new HttpClient(new TestHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }));
        var client = new VndbClient(http);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync("任意标题", CancellationToken.None));

        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task DownloadsOnlyTheThumbnailFromVndb()
    {
        var thumbnail = new Uri("https://t.vndb.org/cv.t/23/123.jpg");
        byte[] bytes = [1, 2, 3];
        int requests = 0;
        using var http = new HttpClient(new TestHandler((request, _) =>
        {
            requests++;
            Assert.Equal(thumbnail, request.RequestUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }));
        var client = new VndbClient(http);

        Assert.Equal(bytes, await client.DownloadCoverAsync(thumbnail, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DownloadCoverAsync(new Uri("https://example.com/cover.jpg"), CancellationToken.None));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task RejectsAnOversizedThumbnail()
    {
        using var http = new HttpClient(new TestHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[1024 * 1024 + 1])
        })));
        var client = new VndbClient(http);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.DownloadCoverAsync(new Uri("https://t.vndb.org/cv.t/23/123.jpg"), CancellationToken.None));
    }

    private sealed class TestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handle(request, cancellationToken);
    }
}
