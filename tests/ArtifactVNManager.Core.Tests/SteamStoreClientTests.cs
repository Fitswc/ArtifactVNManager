using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class SteamStoreClientTests
{
    private const string AppDetails = """
        {"7":{"success":true,"data":{"movies":[
        {"id":1,"name":"Trailer","mp4":{"480":"https://cdn.example/480.mp4","max":"https://cdn.example/max.mp4"},
        "webm":{"max":"https://cdn.example/max.webm"},"hls_h264":"https://cdn.example/master.m3u8"}]}}}
        """;

    [Fact]
    public async Task OpeningMoviePrefersMp4Max()
    {
        using var http = new HttpClient(new TextHandler(_ => AppDetails));
        var client = new SteamStoreClient(http);

        var trailer = await client.ReadOpeningMovieAsync("7", TestContext.Current.CancellationToken);

        Assert.NotNull(trailer);
        Assert.Equal("https://cdn.example/max.mp4", trailer.Address.ToString());
        Assert.Equal(".mp4", trailer.Extension);
        Assert.False(trailer.IsStream);
    }

    [Fact]
    public async Task OpeningMovieFallsBackToHls()
    {
        const string json = """
            {"7":{"success":true,"data":{"movies":[{"id":1,"name":"T","hls_h264":"https://cdn.example/master.m3u8"}]}}}
            """;
        using var http = new HttpClient(new TextHandler(_ => json));
        var client = new SteamStoreClient(http);

        var trailer = await client.ReadOpeningMovieAsync("7", TestContext.Current.CancellationToken);

        Assert.NotNull(trailer);
        Assert.Equal(".ts", trailer.Extension);
        Assert.True(trailer.IsStream);
    }

    [Fact]
    public async Task FindAppIdAcceptsExactNormalizedName()
    {
        const string json = """{"items":[{"id":7,"name":"My Game!"},{"id":9,"name":"Other"}]}""";
        using var http = new HttpClient(new TextHandler(_ => json));
        var client = new SteamStoreClient(http);

        string? appId = await client.FindAppIdAsync("my game", TestContext.Current.CancellationToken);

        Assert.Equal("7", appId);
    }

    [Fact]
    public async Task DownloadWritesFile()
    {
        byte[] payload = Encoding.UTF8.GetBytes("payload-bytes");
        using var http = new HttpClient(new TextHandler(_ => Encoding.UTF8.GetString(payload)));
        var client = new SteamStoreClient(http);
        string path = Path.Combine(Path.GetTempPath(), "avn-steam-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            await client.DownloadAsync(new Uri("https://cdn.example/a.mp4"), path,
                TestContext.Current.CancellationToken);

            Assert.Equal(payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DownloadResumesFromPartialFile()
    {
        byte[] full = Encoding.UTF8.GetBytes("0123456789");
        using var http = new HttpClient(new RangeHandler(request =>
        {
            Assert.Equal(3, request.Headers.Range!.Ranges.Single().From);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(full[3..])
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 9, 10);
            return response;
        }));
        var client = new SteamStoreClient(http);
        string path = Path.Combine(Path.GetTempPath(), "avn-steam-" + Guid.NewGuid().ToString("N") + ".mp4");
        await File.WriteAllBytesAsync(path + ".part", full[..3], TestContext.Current.CancellationToken);
        try
        {
            await client.DownloadAsync(new Uri("https://cdn.example/a.mp4"), path,
                TestContext.Current.CancellationToken);

            Assert.Equal(full, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".part");
        }
    }

    private sealed class TextHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
            });
    }

    private sealed class RangeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
