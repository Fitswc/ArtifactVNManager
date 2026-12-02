using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class SteamStoreClientTests
{
    [Theory]
    [InlineData("""{"mp4":{"max":"https://cdn.example.com/trailer","480":"https://cdn.example.com/alternate"}}""", ".mp4", false)]
    [InlineData("""{"mp4":{"480":"https://cdn.example.com/trailer"},"webm":{"max":"https://cdn.example.com/alternate"}}""", ".mp4", false)]
    [InlineData("""{"webm":{"max":"https://cdn.example.com/trailer"}}""", ".webm", false)]
    [InlineData("""{"hls_h264":"https://cdn.example.com/trailer"}""", ".ts", true)]
    public async Task FindsTrailerFormatWithoutAFileExtension(string movie, string extension, bool isStream)
    {
        using var http = new HttpClient(new FixtureHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/appdetails", request.RequestUri?.AbsolutePath);
            Assert.Contains("appids=123", request.RequestUri?.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$$$"""{"123":{"success":true,"data":{"movies":[{{{{movie}}}}]}}}""")
            });
        }));

        var trailer = Assert.IsType<SteamStoreClient.SteamTrailer>(await new SteamStoreClient(http)
            .ReadOpeningMovieAsync("123", TestContext.Current.CancellationToken));
        Assert.Equal(new Uri("https://cdn.example.com/trailer"), trailer.Address);
        Assert.Equal(extension, trailer.Extension);
        Assert.Equal(isStream, trailer.IsStream);
    }

    [Theory]
    [InlineData("""{"123":{"success":false}}""")]
    [InlineData("""{"123":{"success":true}}""")]
    [InlineData("""{"123":{"success":true,"data":{}}}""")]
    [InlineData("""{"123":{"success":true,"data":{"movies":[]}}}""")]
    [InlineData("""{"123":{"success":true,"data":{"movies":[{"thumbnail":"https://cdn.example.com/preview.jpg"}]}}}""")]
    [InlineData("""{"123":{"success":true,"data":{"movies":[{"mp4":{"max":"relative/path"}}]}}}""")]
    public async Task ReturnsNoTrailerWhenStoreResponseHasNoPlayableMovie(string payload)
    {
        using var http = new HttpClient(new FixtureHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) })));

        Assert.Null(await new SteamStoreClient(http).ReadOpeningMovieAsync("123", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12x")]
    public async Task RejectsInvalidAppIdBeforeSendingRequest(string appId)
    {
        using var http = new HttpClient(new FixtureHandler((_, _) => throw new InvalidOperationException("Unexpected HTTP request.")));

        await Assert.ThrowsAsync<ArgumentException>(nameof(appId), () => new SteamStoreClient(http).ReadOpeningMovieAsync(appId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReportsStoreHttpFailure()
    {
        using var http = new HttpClient(new FixtureHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new SteamStoreClient(http).ReadOpeningMovieAsync("123", TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
    }

    [Fact]
    public async Task CancelsInFlightStoreRequest()
    {
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = new HttpClient(new FixtureHandler(async (_, token) =>
        {
            requestStarted.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("Request should have been cancelled.");
        }));

        var read = new SteamStoreClient(http).ReadOpeningMovieAsync("123", request.Token);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        request.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public async Task FindAppIdUsesNormalizedExactMatch()
    {
        using var http = new HttpClient(new FixtureHandler((request, _) =>
        {
            Assert.Equal("/api/storesearch/", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"items":[{"id":123,"name":"Senren Banka 2"},{"id":456,"name":"Senren Banka"}]}""")
            });
        }));

        Assert.Equal("456", await new SteamStoreClient(http).FindAppIdAsync("Senren * Banka", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FindAppIdReturnsNullBelowFourCharacters()
    {
        using var http = new HttpClient(new FixtureHandler((_, _) => throw new InvalidOperationException("Unexpected HTTP request.")));

        Assert.Null(await new SteamStoreClient(http).FindAppIdAsync(" A-B!C ", TestContext.Current.CancellationToken));
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }
}
