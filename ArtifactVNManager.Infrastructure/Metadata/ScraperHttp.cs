using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Infrastructure.Metadata;

internal static class ScraperHttp
{
    internal const int MaxJsonBytes = 4 * 1024 * 1024;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    internal static HttpClient Client { get; } = CreateClient();

    private static HttpClient CreateClient()
    {
        // 保留重定向响应，让图片下载按各来源的地址规则逐跳校验。
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Fitswc/ArtifactVNManager");
        return client;
    }

    internal static async Task<byte[]> DownloadImageAsync(HttpClient client, Uri address, bool original,
        CancellationToken cancellationToken, Func<Uri, bool>? allowRedirect = null)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(Timeout);
        for (int redirects = 0;; redirects++)
        {
            using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, request.Token)
                .ConfigureAwait(false);
            if (redirects < 2 && allowRedirect is not null && (response.StatusCode is HttpStatusCode.MovedPermanently
                    or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.PermanentRedirect)
                && response.Headers.Location is { } location && Uri.TryCreate(address, location, out var target)
                && allowRedirect(target))
            {
                address = target;
                continue;
            }

            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync((original ? 16 : 2) * 1024 * 1024, request.Token).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(request.Token).ConfigureAwait(false);
        }
    }

    internal static bool IsWebAddress(Uri address) => address.IsAbsoluteUri && address.UserInfo.Length == 0
        && address.Scheme is "https" or "http";
}
