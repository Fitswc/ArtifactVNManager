using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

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
            Assert.Contains("image{thumbnail,url}", json.RootElement.GetProperty("fields").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                                            {"more":true,"results":[
                                              {"id":"v123","title":"Fictional Title","alttitle":"別名","released":"2004-02",
                                               "developers":[{"name":"Studio"},{"name":"Studio"}],"rating":87.1,"description":"游戏简介",
                                               "image":{"thumbnail":"https://t.vndb.org/cv.t/23/123.jpg","url":"https://t.vndb.org/cv/23/123.jpg"},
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
        Assert.Equal(new Uri("https://t.vndb.org/cv/23/123.jpg"), game.CoverOriginal);
        Assert.Null(result.Games[1].CoverThumbnail);
        Assert.Null(result.Games[1].ReleaseDate);
        Assert.Null(result.Games[1].Rating);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChecksTheSelectedNovelForACompleteSteamRelease(bool hasSteam)
    {
        using var http = new HttpClient(new TestHandler(async (request, token) =>
        {
            Assert.Equal("https://api.vndb.org/kana/vn", request.RequestUri?.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var filters = json.RootElement.GetProperty("filters");
            Assert.Equal("""["id","=","v17"]""", filters[1].GetRawText());
            Assert.Equal("""["release","=",["and",["extlink","=","steam"],["rtype","=","complete"]]]""",
                filters[2].GetRawText());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(hasSteam ? """{"results":[{"id":"v17"}]}""" : """{"results":[]}""")
            };
        }));

        Assert.Equal(hasSteam, await new VndbClient(http).HasSteamReleaseAsync("v17", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("""[{"extlinks":[{"name":"steamdb","id":"999"},{"name":"steam","id":"123"}]}]""", "123")]
    [InlineData("""[{"extlinks":[{"name":"steamdb","id":"999"},{"name":"itch","id":"45"}]}]""", null)]
    [InlineData("""[{},{"extlinks":[{"name":"steam","id":"app-123"}]},{"extlinks":[{"name":"steam","id":"456"}]}]""", "456")]
    [InlineData("[]", null)]
    public async Task FindsNumericSteamAppIdAcrossReleaseLinks(string releases, string? appId)
    {
        using var http = new HttpClient(new TestHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/kana/release", request.RequestUri?.AbsolutePath);
            using var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("""["vn","=",["id","=","v17"]]""", query.RootElement.GetProperty("filters").GetRawText());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"results":{{releases}}}""") };
        }));

        Assert.Equal(appId, await new VndbClient(http).FindSteamAppIdAsync("v17", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RejectsMalformedVisualNovelIdBeforeLookingUpSteamAppId()
    {
        using var http = new HttpClient(new TestHandler((_, _) => throw new InvalidOperationException("Unexpected HTTP request.")));

        await Assert.ThrowsAsync<ArgumentException>(() => new VndbClient(http).FindSteamAppIdAsync("r17", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DropsInvalidEntriesAndRetainsTraditionalChineseAndFallbackTitles()
    {
        using var http = new HttpClient(new TestHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                                        {"results":[
                                          {"id":"v","title":"Invalid ID"},
                                          {"id":"v1a","title":"Invalid ID suffix"},
                                          {"title":"Missing ID"},
                                          {"id":"v44","title":"  "},
                                          {"id":"v1","title":"First","alttitle":"原題","released":"2020","rating":10,
                                           "developers":[{"name":"Studio"},{"name":"studio"},{"name":""},{"name":"Other"}],
                                           "titles":[{"lang":"zh-Hant","title":"繁體標題"}]},
                                          {"id":"v2","title":"Last","rating":100},
                                          {"id":"v3","title":"Invalid low rating","rating":9.9},
                                          {"id":"v4","title":"Invalid high rating","rating":100.1}
                                        ]}
                                        """)
        })));

        var results = await new VndbClient(http).SearchAsync("Title", CancellationToken.None);

        Assert.False(results.More);
        Assert.Collection(results.Games,
            first =>
            {
                Assert.Equal("v1", first.Id);
                Assert.Equal("原題", first.OriginalTitle);
                Assert.Equal("繁體標題", first.ChineseTitle);
                Assert.Equal("Studio、Other", first.Developer);
                Assert.Equal("2020", first.ReleaseDate);
                Assert.Equal(1.0, first.Rating);
            },
            last => Assert.Equal(10.0, last.Rating),
            low => Assert.Null(low.Rating),
            high => Assert.Null(high.Rating));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"results\":null}")]
    [InlineData("null")]
    public async Task MissingResultsAreReportedAsAnInvalidResponse(string body)
    {
        using var http = new HttpClient(new TestHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        })));

        await Assert.ThrowsAsync<InvalidDataException>(() => new VndbClient(http).SearchAsync("Title", CancellationToken.None));
    }

    [Fact]
    public async Task BlankSearchDoesNotSendARequest()
    {
        using var http = new HttpClient(new TestHandler((_, _) => throw new InvalidOperationException("Unexpected request.")));

        await Assert.ThrowsAsync<ArgumentException>(() => new VndbClient(http).SearchAsync(" ", CancellationToken.None));
    }

    [Fact]
    public async Task GalleryCombinesScreenshotsWithAllMatchingReleasePages()
    {
        var cover = new Uri("https://t.vndb.org/cv.t/00/1.jpg");
        using var http = new HttpClient(new TestHandler(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var query = json.RootElement;
            int page = query.GetProperty("page").GetInt32();
            var filters = query.GetProperty("filters");
            if (request.RequestUri?.AbsolutePath == "/kana/vn")
            {
                Assert.Equal("v1", filters[2].GetString());
                Assert.Equal("screenshots{thumbnail,url}", query.GetProperty("fields").GetString());
                Assert.Equal(1, page);
                return GalleryResponse("""
                                       {"results":[{"screenshots":[
                                           {"thumbnail":"https://t.vndb.org/sf.t/00/1.jpg","url":"https://t.vndb.org/sf/00/1.jpg"},
                                           {"thumbnail":"https://example.com/untrusted.jpg"}]}],"more":false}
                                       """);
            }

            Assert.Equal("/kana/release", request.RequestUri?.AbsolutePath);
            Assert.Equal("v1", filters[1][2][2].GetString());
            Assert.Equal("images{thumbnail,url,type,vn}", query.GetProperty("fields").GetString());
            return GalleryResponse(page switch
            {
                1 => """
                     {"results":[{"images":[
                         {"thumbnail":"https://t.vndb.org/cv.t/00/1.jpg","type":"pkgfront"},
                         {"thumbnail":"https://t.vndb.org/ri.t/00/2.jpg","url":"https://example.com/untrusted.jpg","type":"pkgback","vn":"v1"},
                         {"thumbnail":"https://t.vndb.org/ri.t/00/3.jpg","type":"pkgfront","vn":"v2"}]}],"more":true}
                     """,
                2 => """
                     {"results":[{"images":[
                         {"thumbnail":"https://t.vndb.org/ri.t/00/2.jpg","type":"pkgback"},
                         {"thumbnail":"https://t.vndb.org/ri.t/00/4.jpg","type":"dig"}]}],"more":false}
                     """,
                _ => throw new InvalidOperationException($"Unexpected gallery page {page}.")
            });
        }));

        var gallery = await new VndbClient(http).GetGalleryAsync("v1", cover, CancellationToken.None);

        Assert.False(gallery.IsIncomplete);
        Assert.Equal(new[]
        {
            new VndbArtwork(new Uri("https://t.vndb.org/sf.t/00/1.jpg"), Original: new Uri("https://t.vndb.org/sf/00/1.jpg")),
            new VndbArtwork(new Uri("https://t.vndb.org/ri.t/00/2.jpg"), "pkgback"),
            new VndbArtwork(new Uri("https://t.vndb.org/ri.t/00/4.jpg"), "dig")
        }, gallery.Images.ToArray());
    }

    [Fact]
    public async Task GalleryKeepsScreenshotsWhenTheReleaseRequestFails()
    {
        using var http = new HttpClient(new TestHandler((request, _) => Task.FromResult(request.RequestUri?.AbsolutePath == "/kana/release"
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : GalleryResponse("""{"results":[{"screenshots":[{"thumbnail":"https://t.vndb.org/sf.t/00/1.jpg"}]}]}"""))));

        var gallery = await new VndbClient(http).GetGalleryAsync("v1", null, CancellationToken.None);

        Assert.True(gallery.IsIncomplete);
        Assert.Null(Assert.Single(gallery.Images).ReleaseType);
    }

    [Fact]
    public async Task SafeGalleryIncludesRatedCoverScreenshotsAndEveryReleasePage()
    {
        using var http = new HttpClient(new TestHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var query = json.RootElement;
            int page = query.GetProperty("page").GetInt32();
            string? fields = query.GetProperty("fields").GetString();
            if (request.RequestUri?.AbsolutePath == "/kana/vn")
            {
                Assert.Equal(1, page);
                Assert.Equal("v1", query.GetProperty("filters")[2].GetString());
                Assert.Equal("image{thumbnail,url,sexual,violence,votecount},screenshots{thumbnail,url,sexual,violence,votecount}", fields);
                return GalleryResponse("""
                                       {"results":[{
                                         "image":{"url":"https://t.vndb.org/cv/00/1.jpg","sexual":0,"violence":0,"votecount":2},
                                         "screenshots":[
                                           {"url":"https://t.vndb.org/sf/00/1.jpg","sexual":0,"violence":0,"votecount":4},
                                           {"url":"https://t.vndb.org/sf/00/2.jpg","sexual":0.2,"violence":0,"votecount":4},
                                           {"url":"https://t.vndb.org/sf/00/3.jpg","sexual":0,"violence":1,"votecount":4},
                                           {"url":"https://t.vndb.org/sf/00/4.jpg","sexual":0,"violence":0,"votecount":0},
                                           {"url":"https://t.vndb.org/sf/00/5.jpg","sexual":0,"votecount":4},
                                           {"url":"https://example.com/image.jpg","sexual":0,"violence":0,"votecount":4}
                                         ]}],"more":false}
                                       """);
            }

            Assert.Equal("/kana/release", request.RequestUri?.AbsolutePath);
            Assert.Equal("v1", query.GetProperty("filters")[1][2][2].GetString());
            Assert.Equal("images{thumbnail,url,sexual,violence,votecount,type,vn}", fields);
            return GalleryResponse(page switch
            {
                1 => """
                     {"results":[{"images":[
                       {"url":"https://t.vndb.org/cv/00/1.jpg","sexual":0,"violence":0,"votecount":2},
                       {"url":"https://t.vndb.org/ri/00/1.jpg","sexual":0,"violence":0,"votecount":1,"vn":"v2"}
                     ]}],"more":true}
                     """,
                2 => """
                     {"results":[{"images":[
                       {"thumbnail":"https://t.vndb.org/ri.t/00/2.jpg","sexual":0,"violence":0,"votecount":3,"type":"pkgback","vn":"v1"}
                     ]}],"more":false}
                     """,
                _ => throw new InvalidOperationException($"Unexpected release page {page}.")
            });
        }));

        var gallery = await new VndbScraper(new VndbClient(http)).GetSafeGalleryAsync("v1", TestContext.Current.CancellationToken);

        Assert.False(gallery.IsIncomplete);
        Assert.Equal(new[] { "/cv/00/1.jpg", "/sf/00/1.jpg", "/ri.t/00/2.jpg" },
            gallery.Images.Select(image => (image.Original ?? image.Thumbnail).AbsolutePath));
    }

    [Fact]
    public async Task SafeGalleryKeepsEarlierReleaseImagesWhenALaterPageFails()
    {
        using var http = new HttpClient(new TestHandler(async (request, token) =>
        {
            if (request.RequestUri?.AbsolutePath == "/kana/vn")
                return GalleryResponse("""{"results":[{"screenshots":[]}],"more":false}""");

            Assert.Equal("/kana/release", request.RequestUri?.AbsolutePath);
            using var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return query.RootElement.GetProperty("page").GetInt32() switch
            {
                1 => GalleryResponse("""
                                     {"results":[{"images":[{"url":"https://t.vndb.org/ri/00/1.jpg","sexual":0,"violence":0,"votecount":3}]}],"more":true}
                                     """),
                2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                _ => throw new InvalidOperationException("Unexpected release page.")
            };
        }));

        var gallery = await new VndbScraper(new VndbClient(http)).GetSafeGalleryAsync("v1", TestContext.Current.CancellationToken);

        Assert.True(gallery.IsIncomplete);
        Assert.Equal("/ri/00/1.jpg", Assert.Single(gallery.Images).Original?.AbsolutePath);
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
        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadCoverAsync(new Uri("https://example.com/cover.jpg"), CancellationToken.None));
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

        await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadCoverAsync(new Uri("https://t.vndb.org/cv.t/23/123.jpg"), CancellationToken.None));
    }

    [Theory]
    [InlineData("/cv.t/23/123.jpg")]
    [InlineData("http://t.vndb.org/cv.t/23/123.jpg")]
    [InlineData("https://t.vndb.org:8443/cv.t/23/123.jpg")]
    [InlineData("https://name@t.vndb.org/cv.t/23/123.jpg")]
    public async Task RejectsUnsupportedThumbnailAddressesBeforeSendingARequest(string address)
    {
        using var http = new HttpClient(new TestHandler((_, _) => throw new InvalidOperationException("Unexpected request.")));

        await Assert.ThrowsAsync<ArgumentException>(() => new VndbClient(http)
            .DownloadCoverAsync(new Uri(address, UriKind.RelativeOrAbsolute), CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingAnInFlightRequestReachesTheTransport(bool downloadCover)
    {
        var requestStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testCancellation = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        using var http = new HttpClient(new TestHandler(async (_, token) =>
        {
            requestStarted.SetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var client = new VndbClient(http);
        Task operation = downloadCover
            ? client.DownloadCoverAsync(new Uri("https://t.vndb.org/cv.t/23/123.jpg"), cancellation.Token)
            : client.SearchAsync("Title", cancellation.Token);

        var transportToken = await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), testCancellation);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(5), testCancellation));
        Assert.True(transportToken.IsCancellationRequested);
    }

    [Fact]
    public async Task PreviewDownloadsTheOriginalWithItsOwnSizeLimit()
    {
        var original = new Uri("https://t.vndb.org/sf/00/1.jpg");
        byte[] largerThanAThumbnail = new byte[1024 * 1024 + 1];
        int requests = 0;
        using var http = new HttpClient(new TestHandler((request, _) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(original, request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(largerThanAThumbnail)
            });
        }));
        var client = new VndbClient(http);

        Assert.Equal(largerThanAThumbnail.Length, (await client.DownloadOriginalAsync(original, CancellationToken.None)).Length);
        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadOriginalAsync(new Uri("https://example.com/screenshot.jpg"), CancellationToken.None));
        Assert.Equal(1, requests);
    }

    private static HttpResponseMessage GalleryResponse(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class TestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handle(request, cancellationToken);
    }
}
