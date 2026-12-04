using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Infrastructure.Metadata;

/// Reads the official trailer links published by Steam's public appdetails endpoint and downloads
/// the file straight from Valve's CDN. Nothing is re-encoded and no third-party downloader is used.
public sealed class SteamStoreClient
{
    private const long MaxMovieBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    // Valve answers appdetails for every store page; the movies filter keeps the payload small.
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly HttpClient _httpClient;

    public SteamStoreClient() : this(SharedClient)
    {
    }

    public SteamStoreClient(HttpClient httpClient) => _httpClient = httpClient;

    public sealed record SteamTrailer(Uri Address, string Extension)
    {
        public bool IsStream => Extension == ".ts";
    }

    public async Task<SteamTrailer?> ReadOpeningMovieAsync(string appId, CancellationToken cancellationToken)
    {
        if (appId.Length == 0 || !appId.All(char.IsAsciiDigit))
            throw new ArgumentException("Steam AppID 无效。", nameof(appId));

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(MetadataTimeout);
        var address = new Uri($"https://store.steampowered.com/api/appdetails?appids={appId}&filters=movies&l=english");
        return await ReadMetadataAsync(address, root => ReadTrailer(root, appId), request.Token).ConfigureAwait(false);
    }

    private static SteamTrailer? ReadTrailer(JsonElement root, string appId)
    {
        if (!root.TryGetProperty(appId, out var app)
            || !app.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True
            || !app.TryGetProperty("data", out var data)
            || !data.TryGetProperty("movies", out var movies) || movies.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var movie in movies.EnumerateArray())
        {
            // mp4/webm play everywhere LibVLC runs; newer payloads only ship HLS/DASH manifests.
            if (BestQuality(movie, "mp4") is { } mp4)
                return new SteamTrailer(mp4, ".mp4");
            if (BestQuality(movie, "webm") is { } webm)
                return new SteamTrailer(webm, ".webm");
            if (DirectUrl(movie, "hls_h264") is { } hls)
                return new SteamTrailer(hls, ".ts");
        }

        return null;
    }

    public async Task DownloadAsync(Uri address, string destinationPath, CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(DownloadTimeout);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string partial = destinationPath + ".part";

        // Resume from a kept .part; the CDN supports Range, so a dropped connection no longer
        // restarts the whole trailer. A stale partial that the server rejects is discarded once.
        for (int attempt = 0; ; attempt++)
        {
            long existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            using var message = new HttpRequestMessage(HttpMethod.Get, address);
            if (existing > 0)
                message.Headers.Range = new RangeHeaderValue(existing, null);
            using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, request.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0 && attempt == 0)
            {
                File.Delete(partial);
                continue;
            }

            response.EnsureSuccessStatusCode();
            long received = response.StatusCode == HttpStatusCode.PartialContent ? existing : 0;
            if (response.Content.Headers.ContentLength is { } remaining && received + remaining > MaxMovieBytes)
                throw new InvalidDataException("Steam 宣传片超过大小上限。");

            await using (var source = await response.Content.ReadAsStreamAsync(request.Token).ConfigureAwait(false))
            await using (var target = new FileStream(partial, received > 0 ? FileMode.Append : FileMode.Create,
                             FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(), request.Token).ConfigureAwait(false)) != 0)
                {
                    received += read;
                    if (received > MaxMovieBytes)
                        throw new InvalidDataException("Steam 宣传片超过大小上限。");
                    await target.WriteAsync(buffer.AsMemory(0, read), request.Token).ConfigureAwait(false);
                }
            }

            File.Move(partial, destinationPath, overwrite: true);
            return;
        }
    }


    /// Last resort for entries without any Steam link: look the title up in the public store
    /// search and accept only a normalized exact match, so a wrong trailer is never attached.
    public async Task<string?> FindAppIdAsync(string title, CancellationToken cancellationToken)
    {
        string term = Normalize(title);
        if (term.Length < 4)
            return null;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(MetadataTimeout);
        var address = new Uri(
            $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title.Trim())}&l=english&cc=us");
        return await ReadMetadataAsync(address, root => FindMatchingAppId(root, term), request.Token).ConfigureAwait(false);
    }

    private async Task<T> ReadMetadataAsync<T>(Uri address, Func<JsonElement, T> read, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, default, cancellationToken).ConfigureAwait(false);
        // 在文档释放前完成转换。返回值不得继续引用这个 JsonDocument 的元素。
        return read(document.RootElement);
    }

    private static string? FindMatchingAppId(JsonElement root, string term)
    {
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("name", out var name) || Normalize(name.GetString() ?? "") != term)
                continue;
            if (item.TryGetProperty("id", out var id) && id.TryGetInt64(out long appId) && appId > 0)
                return appId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return null;
    }

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static Uri? DirectUrl(JsonElement movie, string property) =>
        movie.TryGetProperty(property, out var value)
        && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) ? uri : null;

    private static Uri? BestQuality(JsonElement movie, string format)
    {
        if (!movie.TryGetProperty(format, out var qualities) || qualities.ValueKind != JsonValueKind.Object)
            return null;

        return DirectUrl(qualities, "max") ?? DirectUrl(qualities, "480");
    }
}
