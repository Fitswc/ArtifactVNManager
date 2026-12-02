using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Views;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

public sealed class OpeningVideoRecorderTests
{
    private static readonly Uri Playlist = new("https://cdn.example.com/trailers/main.m3u8");

    [Theory]
    [InlineData("#EXTM3U\n#EXTINF:10.5,\n1.ts\n#EXTINF:10.5,\n2.ts\n#EXTINF:10.5,\n3.ts", 31.5)]
    [InlineData("#EXTM3U\r\n\r\n# A comment\r\n#EXTINF:10.5,\r\n1.ts\r\n#EXT-X-ENDLIST", 10.5)]
    [InlineData("#EXTM3U\n#EXT-X-TARGETDURATION:11\n#EXT-X-ENDLIST", 0)]
    public async Task ReadsOnlyExtInfDurations(string manifest, double seconds)
    {
        using var http = new HttpClient(new PlaylistHandler(_ => manifest));

        Assert.Equal(TimeSpan.FromSeconds(seconds),
            await OpeningVideoRecorder.ReadDurationAsync(http, Playlist, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FollowsMasterPlaylistToTheFirstVariant()
    {
        var requests = new List<Uri>();
        using var http = new HttpClient(new PlaylistHandler(address =>
        {
            requests.Add(address);
            return address.AbsolutePath switch
            {
                "/trailers/main.m3u8" => "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1000\n\n# comment\nfirst/main.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=2000\nsecond.m3u8",
                "/trailers/first/main.m3u8" => "#EXTM3U\n#EXTINF:12.5,\n1.ts",
                _ => throw new InvalidOperationException($"Unexpected playlist {address}.")
            };
        }));

        Assert.Equal(TimeSpan.FromSeconds(12.5),
            await OpeningVideoRecorder.ReadDurationAsync(http, Playlist, TestContext.Current.CancellationToken));
        Assert.Equal([Playlist, new Uri(Playlist, "first/main.m3u8")], requests);
    }

    private sealed class PlaylistHandler(Func<Uri, string> manifest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest(request.RequestUri!)) });
    }
}
