using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Metadata;

public sealed class VndbClient(HttpClient httpClient)
{
    private static readonly Uri VisualNovels = new("https://api.vndb.org/kana/vn");
    private static readonly Uri Releases = new("https://api.vndb.org/kana/release");
    private static readonly Uri Characters = new("https://api.vndb.org/kana/character");
    private static readonly Uri UserList = new("https://api.vndb.org/kana/ulist");
    private const int MaxThumbnailBytes = 1024 * 1024;
    private const int MaxOriginalBytes = 16 * 1024 * 1024;
    private const int ArtworkRetryCount = 2;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaximumArtworkRetryDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan KanaRateLimitWindow = TimeSpan.FromMinutes(5);
    // VNDB's limit is a request *rate*, not "one at a time". A global mutex held across the whole
    // request (including retry backoff) collapsed the configured download concurrency to one; now a
    // few requests overlap and admissions are paced instead.
    private const int GalleryConcurrency = 3;
    private static readonly TimeSpan GalleryInterval = TimeSpan.FromMilliseconds(1500);
    private static readonly SemaphoreSlim GallerySlots = new(GalleryConcurrency, GalleryConcurrency);
    private readonly SemaphoreSlim _galleryPace = new(1);
    private long _lastGalleryRequest;

    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = RequestTimeout
    };

    private static VndbJsonContext Json => VndbJsonContext.Default;

    public VndbClient() : this(SharedClient)
    {
    }

    public async Task<VndbSearchResult> SearchAsync(string title, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var query = new VndbQuery(new JsonArray("search", "=", title.Trim()),
            "title,alttitle,titles{lang,title,main},developers{name},released,rating,description,image{thumbnail,url},tags{name,spoiler},length_minutes,extlinks{url,label}",
            "searchrank", 30);
        using var response = await httpClient.PostAsJsonAsync(VisualNovels, query, Json.VndbQuery, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("VNDB 查询过于频繁，请稍后重试。", null, response.StatusCode);
        response.EnsureSuccessStatusCode();

        var page = await response.Content.ReadFromJsonAsync(Json.VndbPage, cancellationToken).ConfigureAwait(false);
        if (page?.Results is null)
            throw new InvalidDataException("VNDB 返回的数据缺少搜索结果。");

        var games = page.Results
            .Where(item => IsVisualNovelId(item.Id) && !string.IsNullOrWhiteSpace(item.Title))
            .Select(ToGame).ToArray();
        return new VndbSearchResult(games, page.More);
    }

    // The VN-level extlinks are sparse; Steam releases almost always carry the shop link on the
    // release row, so ask for those links directly and read the numeric id off the steam entry.
    public async Task<string?> FindSteamAppIdAsync(string vnId, CancellationToken cancellationToken)
    {
        if (!IsVisualNovelId(vnId))
            throw new ArgumentException("VNDB 游戏编号无效。", nameof(vnId));

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(RequestTimeout);
        var query = new VndbQuery(new JsonArray("vn", "=", new JsonArray("id", "=", vnId)),
            "extlinks{name,id,url,label}", "id", 50);
        using var response = await httpClient.PostAsJsonAsync(Releases, query, Json.VndbQuery, request.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, request.Token).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(request.Token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, default, request.Token).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var release in results.EnumerateArray())
        {
            if (!release.TryGetProperty("extlinks", out var links) || links.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var link in links.EnumerateArray())
            {
                if (!link.TryGetProperty("name", out var name) || name.GetString() != "steam")
                    continue;
                if (link.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } appId
                    && appId.All(char.IsAsciiDigit))
                    return appId;
            }
        }

        return null;
    }

    public async Task<VndbPlayState?> ReadPlayStateAsync(string gameId, string token, CancellationToken cancellationToken)
    {
        if (!IsVisualNovelId(gameId))
            throw new ArgumentException("VNDB 游戏编号无效。", nameof(gameId));
        if (string.IsNullOrWhiteSpace(token) || token.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            throw new ArgumentException("VNDB API Token 格式无效。", nameof(token));

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(RequestTimeout);
        var query = new VndbQuery(new JsonArray("id", "=", gameId), "vote,labels.id", "id", 1);
        using var message = new HttpRequestMessage(HttpMethod.Post, UserList);
        message.Headers.Authorization = new AuthenticationHeaderValue("token", token);
        message.Content = JsonContent.Create(query, Json.VndbQuery);
        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, request.Token)
            .ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new HttpRequestException("VNDB 拒绝读取游玩记录，请检查 Token 和 listread 权限。", null, response.StatusCode);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("VNDB 查询过于频繁，请稍后重试。", null, response.StatusCode);
        response.EnsureSuccessStatusCode();

        await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, request.Token).ConfigureAwait(false);
        var page = await response.Content.ReadFromJsonAsync(Json.VndbUserListPage, request.Token).ConfigureAwait(false);
        if (page?.Results is null)
            throw new InvalidDataException("VNDB 返回的数据缺少游玩记录。");

        var entry = page.Results.FirstOrDefault(item => item.Id == gameId);
        if (entry is null)
            return null;
        int[] labels = (entry.Labels ?? []).Select(label => label.Id).Distinct().ToArray();
        int[] active = labels.Where(id => id is >= 1 and <= 4).ToArray();
        // 多个 1–4 号状态标签并存时返回空状态，由同步调用方保留本地值。参见 docs/scrapers.md。
        string? status = active switch
        {
            [1] => "playing",
            [2] => "completed",
            [3] => "on_hold",
            [4] => "dropped",
            [] when labels.Contains(5) => "want_to_play",
            _ => null
        };
        return new VndbPlayState(status, entry.Vote is >= 10 and <= 100 ? entry.Vote / 10.0 : null);
    }

    public async Task<bool> HasSteamReleaseAsync(string gameId, CancellationToken cancellationToken)
    {
        if (!IsVisualNovelId(gameId))
            throw new ArgumentException("VNDB 游戏编号无效。", nameof(gameId));

        var release = new JsonArray("and", new JsonArray("extlink", "=", "steam"), new JsonArray("rtype", "=", "complete"));
        var filters = new JsonArray("and", new JsonArray("id", "=", gameId), new JsonArray("release", "=", release));
        var query = new VndbQuery(filters, "id", "id", 1);
        using var response = await httpClient.PostAsJsonAsync(VisualNovels, query, Json.VndbQuery, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadFromJsonAsync(Json.VndbPage, cancellationToken).ConfigureAwait(false);
        return (page?.Results ?? throw new InvalidDataException("VNDB 未返回发行版列表。")).Length > 0;
    }

    public async Task<VndbArtworkGallery> GetGalleryAsync(string gameId, Uri? coverThumbnail, CancellationToken cancellationToken)
    {
        if (!IsVisualNovelId(gameId))
            throw new ArgumentException("VNDB 游戏编号无效。", nameof(gameId));

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(RequestTimeout);
        var screenshots = ReadGalleryAsync(VisualNovels, new JsonArray("id", "=", gameId),
            "screenshots{thumbnail,url}", 1, gameId, request.Token);
        var releases = ReadGalleryAsync(Releases, ReleaseArtworkFilter(gameId),
            "images{thumbnail,url,type,vn}", 100, gameId, request.Token);
        var sources = await Task.WhenAll(screenshots, releases).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var images = sources.SelectMany(source => source.Images)
            .Where(image => image.Thumbnail != coverThumbnail).DistinctBy(image => image.Thumbnail).ToArray();
        return new(images, sources.Any(source => source.IsIncomplete));
    }

    internal async Task<VndbArtworkGallery> GetSafeGalleryAsync(string gameId, CancellationToken cancellationToken)
    {
        if (!IsVisualNovelId(gameId))
            throw new ArgumentException("VNDB 游戏编号无效。", nameof(gameId));

        const string artwork = "thumbnail,url,sexual,violence,votecount";
        var novel = ReadGalleryAsync(VisualNovels, new JsonArray("id", "=", gameId),
            $"image{{{artwork}}},screenshots{{{artwork}}}", 1, gameId, cancellationToken, safeOnly: true);
        var releases = ReadGalleryAsync(Releases, ReleaseArtworkFilter(gameId),
            $"images{{{artwork},type,vn}}", 100, gameId, cancellationToken, safeOnly: true);
        var sources = await Task.WhenAll(novel, releases).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        // 同一张图可能同时来自条目和发行版，去重时优先保留标记为封面的结果。
        return new(sources.SelectMany(source => source.Images)
                .GroupBy(image => image.Original ?? image.Thumbnail)
                .Select(images => images.FirstOrDefault(image => image.IsCover) ?? images.First()).ToArray(),
            sources.Any(source => source.IsIncomplete));
    }

    private static JsonArray ReleaseArtworkFilter(string gameId) =>
        new("and", new JsonArray("vn", "=", new JsonArray("id", "=", gameId)), new JsonArray("image", "!=", null));

    private async Task<VndbArtworkGallery> ReadGalleryAsync(Uri endpoint, JsonArray filters, string fields, int pageSize,
        string gameId, CancellationToken cancellationToken, bool safeOnly = false)
    {
        var images = new List<VndbArtwork>();
        try
        {
            for (int page = 1;; page++)
            {
                var query = new VndbQuery(filters, fields, "id", pageSize, page);
                using var response = safeOnly
                    ? await ReadSafeGalleryPageAsync(endpoint, query, cancellationToken).ConfigureAwait(false)
                    : await httpClient.PostAsJsonAsync(endpoint, query, Json.VndbQuery, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync(Json.VndbArtworkPage, cancellationToken).ConfigureAwait(false);
                if (result?.Results is not { Length: > 0 } entries)
                    return new(images, result?.Results is null || result.More);

                foreach (var entry in entries)
                {
                    var imagesInEntry = entry.Screenshots ?? entry.Images ?? [];
                    if (safeOnly && entry.Image is { } cover)
                        imagesInEntry = [cover, .. imagesInEntry];
                    foreach (var image in imagesInEntry)
                    {
                        if (image.Vn is not null && image.Vn != gameId || safeOnly && image is not { Sexual: 0, Violence: 0, Votecount: > 0 })
                            continue;

                        var original = ParseImageUri(image.Url);
                        var thumbnail = ParseImageUri(image.Thumbnail) ?? (safeOnly ? original : null);
                        if (thumbnail is not null)
                            images.Add(new(thumbnail, endpoint == VisualNovels ? null : image.Type ?? "release", original,
                                IsCover: safeOnly && (ReferenceEquals(entry.Image, image) || image.Type == "pkgfront")));
                    }
                }
                if (!result.More || endpoint == VisualNovels)
                    return new(images, false);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or JsonException or IOException)
        {
            if (!cancellationToken.IsCancellationRequested)
                System.Diagnostics.Trace.TraceWarning("Could not read VNDB artwork for {0} from {1}: {2}", gameId, endpoint, error.Message);
            return new(images, true);
        }
    }

    private async Task<HttpResponseMessage> ReadSafeGalleryPageAsync(Uri endpoint, VndbQuery query, CancellationToken token) =>
        await SendArtworkRequestAsync(async requestToken =>
        {
            var response = await httpClient.PostAsJsonAsync(endpoint, query, Json.VndbQuery, requestToken).ConfigureAwait(false);
            try
            {
                if (response.IsSuccessStatusCode)
                    await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, requestToken).ConfigureAwait(false);
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }, token, isKana: true, admit: AdmitGalleryRequestAsync).ConfigureAwait(false);

    // Takes a concurrency slot and spaces request starts so Kana's rate limit still holds, without
    // serialising everything behind a single mutex.
    private async Task<IDisposable> AdmitGalleryRequestAsync(CancellationToken token)
    {
        await GallerySlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _galleryPace.WaitAsync(token).ConfigureAwait(false);
            try
            {
                long remaining = (long)GalleryInterval.TotalMilliseconds
                                 - (Environment.TickCount64 - _lastGalleryRequest);
                if (remaining > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(remaining), token).ConfigureAwait(false);
                _lastGalleryRequest = Environment.TickCount64;
            }
            finally
            {
                _galleryPace.Release();
            }
        }
        catch
        {
            GallerySlots.Release();
            throw;
        }

        return new GalleryLease();
    }

    private sealed class GalleryLease : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                GallerySlots.Release();
        }
    }

    public Task<byte[]> DownloadCoverAsync(Uri thumbnail, CancellationToken cancellationToken) =>
        DownloadImageAsync(thumbnail, MaxThumbnailBytes, cancellationToken);

    public Task<byte[]> DownloadOriginalAsync(Uri original, CancellationToken cancellationToken) =>
        DownloadImageAsync(original, MaxOriginalBytes, cancellationToken);

    private async Task<byte[]> DownloadImageAsync(Uri address, int maxBytes, CancellationToken cancellationToken)
    {
        if (!IsVndbImage(address))
            throw new ArgumentException("VNDB 图片地址无效。", nameof(address));

        using var response = await SendArtworkRequestAsync(
            token => httpClient.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        download.CancelAfter(RequestTimeout);
        await response.Content.LoadIntoBufferAsync(maxBytes, download.Token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(download.Token).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> SendArtworkRequestAsync(Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken token, bool isKana = false, Func<CancellationToken, Task<IDisposable>>? admit = null)
    {
        for (int attempt = 0;; attempt++)
        {
            // Admission happens outside the timed region: waiting for a slot or sleeping before a
            // retry must not consume the request timeout or keep a slot busy.
            IDisposable? lease = admit is null ? null : await admit(token).ConfigureAwait(false);
            TimeSpan delay = TimeSpan.Zero;
            HttpResponseMessage? response = null;
            try
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                request.CancelAfter(RequestTimeout);
                try
                {
                    response = await send(request.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (attempt < ArtworkRetryCount && !token.IsCancellationRequested
                                              && error is (HttpRequestException { StatusCode: null } or OperationCanceledException))
                {
                    delay = TimeSpan.FromSeconds(attempt + 1);
                }

                if (response is not null)
                {
                    if (attempt == ArtworkRetryCount || !IsRetryableStatus(response.StatusCode))
                        return response;

                    delay = RetryDelay(response, attempt, isKana);
                    if (delay > MaximumArtworkRetryDelay)
                        return response;

                    response.Dispose();
                }
            }
            finally
            {
                lease?.Dispose();
            }

            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token).ConfigureAwait(false);
        }
    }

    private static bool IsRetryableStatus(HttpStatusCode status) => status is HttpStatusCode.TooManyRequests
        or HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt, bool isKana)
    {
        bool throttled = response.StatusCode == HttpStatusCode.TooManyRequests;
        var retryAfter = response.Headers.RetryAfter;
        var limit = isKana && throttled ? KanaRateLimitWindow : MaximumArtworkRetryDelay;
        var delay = retryAfter?.Delta
            ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow
                : throttled
                    ? isKana ? (attempt == 0 ? TimeSpan.FromMinutes(1) : KanaRateLimitWindow)
                        : TimeSpan.FromSeconds(attempt == 0 ? 15 : 60)
                    : TimeSpan.FromSeconds(attempt + 1));
        // A server-requested delay beyond the cap is reported to the caller instead of waiting.
        return delay > limit ? TimeSpan.MaxValue : delay;
    }

    // VNDB lists the Steam shop page under extlinks; the store API needs the numeric AppID from it.
    private static string? FindSteamAppId(VndbExtLink[]? links)
    {
        foreach (var address in links ?? [])
        {
            if (!Uri.TryCreate(address.Url, UriKind.Absolute, out var uri)
                || !uri.Host.EndsWith("steampowered.com", StringComparison.OrdinalIgnoreCase))
                continue;
            string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2 && segments[0].Equals("app", StringComparison.OrdinalIgnoreCase)
                && segments[1].Length > 0 && segments[1].All(char.IsAsciiDigit))
                return segments[1];
        }

        return null;
    }

    private static Uri? ParseImageUri(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsVndbImage(uri) ? uri : null;

    private static bool IsVndbImage(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == "t.vndb.org"
        && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private static bool IsVisualNovelId(string? id) =>
        id is { Length: > 1 } && id[0] == 'v' && id.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    public async Task<GameCharacter[]> ReadCharactersAsync(string vnId, CancellationToken cancellationToken)
    {
        var query = new VndbQuery(new JsonArray("vn", "=", vnId), "name,original,image{url,thumbnail}", "id", 100);
        using var response = await httpClient.PostAsJsonAsync(Characters, query, Json.VndbQuery, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("VNDB 查询过于频繁，请稍后重试。", null, response.StatusCode);
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadFromJsonAsync(Json.VndbCharacterPage, cancellationToken)
            .ConfigureAwait(false);
        return page?.Results is null
            ? []
            : [.. page.Results.Select(ToCharacter).OfType<GameCharacter>()];
    }

    private static GameCharacter? ToCharacter(VndbCharacterEntry entry)
    {
        string? name = entry.Original ?? entry.Name;
        if (string.IsNullOrWhiteSpace(name))
            return null;

        long? id = entry.Id is { Length: > 1 } raw && long.TryParse(raw.AsSpan(1), out long parsed) ? parsed : null;
        return new GameCharacter(name.Trim(), null, id, null, null,
            ParseImageUri(entry.Image?.Thumbnail) ?? ParseImageUri(entry.Image?.Url));
    }

    private static VndbGame ToGame(VndbEntry entry)
    {
        var titles = entry.Titles ?? [];
        var original = titles.FirstOrDefault(title => title.Main)?.Title ?? entry.AltTitle;
        var chinese = titles.FirstOrDefault(title => title.Lang is "zh" or "zh-Hans")?.Title
            ?? titles.FirstOrDefault(title => title.Lang == "zh-Hant")?.Title;
        var developer = string.Join("、", (entry.Developers ?? []).Select(company => company.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase));
        var date = GameReleaseDate.GetYear(entry.Released) is not null ? entry.Released : null;
        var rating = entry.Rating is >= 10 and <= 100 ? entry.Rating / 10 : null;
        var details = new ScrapedGameDetails(
            Tags: entry.Tags?.Where(tag => tag.Spoiler == 0).Select(tag => tag.Name).OfType<string>().Distinct().ToArray(),
            LengthMinutes: entry.LengthMinutes is > 0 ? entry.LengthMinutes : null,
            Aliases: titles.Select(title => title.Title).Append(entry.AltTitle).OfType<string>().Distinct().ToArray(),
            SteamAppId: FindSteamAppId(entry.ExtLinks));

        return new VndbGame(entry.Id!, entry.Title!, original, chinese,
            developer.Length == 0 ? null : developer, date, rating, entry.Description,
            ParseImageUri(entry.Image?.Thumbnail), ParseImageUri(entry.Image?.Url), details);
    }
}

public sealed record VndbSearchResult(IReadOnlyList<VndbGame> Games, bool More);

public sealed record VndbArtwork(Uri Thumbnail, string? ReleaseType = null, Uri? Original = null, bool IsCover = false);

public sealed record VndbArtworkGallery(IReadOnlyList<VndbArtwork> Images, bool IsIncomplete);

internal sealed record VndbQuery(
    JsonArray Filters,
    string Fields,
    string Sort,
    int Results,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? Page = null);

internal sealed record VndbPage(VndbEntry[]? Results, bool More);

internal sealed record VndbCharacterPage(VndbCharacterEntry[]? Results);

internal sealed record VndbCharacterEntry(string? Id, string? Name, string? Original, VndbImage? Image);

internal sealed record VndbArtworkPage(VndbArtworkEntry[]? Results, bool More);

internal sealed record VndbArtworkEntry(VndbArtworkImage[]? Screenshots, VndbArtworkImage[]? Images, VndbArtworkImage? Image);

internal sealed record VndbArtworkImage(
    string? Thumbnail,
    string? Type,
    string? Vn,
    string? Url,
    double? Sexual,
    double? Violence,
    int? Votecount);

internal sealed record VndbEntry(
    string? Id,
    string? Title,
    [property: JsonPropertyName("alttitle")]
    string? AltTitle,
    VndbTitle[]? Titles,
    VndbDeveloper[]? Developers,
    string? Released,
    double? Rating,
    string? Description,
    VndbImage? Image,
    VndbTag[]? Tags,
    [property: JsonPropertyName("length_minutes")]
    int? LengthMinutes,
    [property: JsonPropertyName("extlinks")]
    VndbExtLink[]? ExtLinks);

internal sealed record VndbTag(string? Name, int? Spoiler);

internal sealed record VndbImage(string? Thumbnail, string? Url);

internal sealed record VndbExtLink(string? Url, string? Label);

internal sealed record VndbTitle(string? Lang, string? Title, bool Main);

internal sealed record VndbDeveloper(string? Name);

internal sealed record VndbUserListPage(VndbUserListEntry[]? Results);

internal sealed record VndbUserListEntry(string? Id, int? Vote, VndbUserListLabel[]? Labels);

internal sealed record VndbUserListLabel(int Id);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(VndbQuery))]
[JsonSerializable(typeof(VndbPage))]
[JsonSerializable(typeof(VndbCharacterPage))]
[JsonSerializable(typeof(VndbArtworkPage))]
[JsonSerializable(typeof(VndbUserListPage))]
[JsonSerializable(typeof(VndbGame))]
internal partial class VndbJsonContext : JsonSerializerContext;
