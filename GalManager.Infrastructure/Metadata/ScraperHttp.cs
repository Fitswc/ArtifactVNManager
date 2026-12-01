using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace GalManager.Infrastructure.Metadata;

internal static class ScraperHttp
{
    internal const int MaxJsonBytes = 4 * 1024 * 1024;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    internal static HttpClient Client { get; } = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GalManager/0.1 (desktop visual novel library)");
        return client;
    }

    internal static async Task<byte[]> DownloadImageAsync(HttpClient client, Uri address, bool original,
        CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(Timeout);
        using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, request.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync((original ? 16 : 2) * 1024 * 1024, request.Token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(request.Token).ConfigureAwait(false);
    }

    internal static bool IsWebAddress(Uri address) => address.IsAbsoluteUri && address.UserInfo.Length == 0
        && address.Scheme is "https" or "http";
}
