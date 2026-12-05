using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Views;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

public sealed class OpeningVideoRecorderTests
{
    private const string Master = """
        #EXTM3U
        #EXT-X-STREAM-INF:BANDWIDTH=800000
        media-720.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=2000000
        media-1080.m3u8
        """;

    private const string Media = """
        #EXTM3U
        #EXTINF:30.0,
        seg-1.ts
        #EXTINF:30.0,
        seg-2.ts
        #EXT-X-ENDLIST
        """;

    [Fact]
    public async Task ReadDurationFollowsMasterAndSumsSegments()
    {
        using var http = new HttpClient(new TextHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/master.m3u8" => Master,
            _ => Media
        }));

        TimeSpan duration = await OpeningVideoRecorder.ReadDurationAsync(http,
            new Uri("https://example.com/master.m3u8"), TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(60), duration);
    }

    [Fact]
    public async Task ReadDurationReturnsZeroForUnparseablePlaylist()
    {
        using var http = new HttpClient(new TextHandler(_ => "#EXTM3U"));

        TimeSpan duration = await OpeningVideoRecorder.ReadDurationAsync(http,
            new Uri("https://example.com/empty.m3u8"), TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, duration);
    }

    private sealed class TextHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/vnd.apple.mpegurl")
            });
    }
}
