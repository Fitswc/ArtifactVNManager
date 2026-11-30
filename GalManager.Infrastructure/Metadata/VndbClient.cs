using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Library;

namespace GalManager.Infrastructure.Metadata;

public sealed class VndbClient(HttpClient httpClient)
{
    private static readonly Uri VisualNovels = new("https://api.vndb.org/kana/vn");
    private const int MaxThumbnailBytes = 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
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
        var query = new VndbQuery(["search", "=", title.Trim()],
            "title,alttitle,titles{lang,title,main},developers{name},released,rating,description,image.thumbnail",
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

    public async Task<byte[]> DownloadCoverAsync(Uri thumbnail, CancellationToken cancellationToken)
    {
        if (!IsVndbThumbnail(thumbnail))
            throw new ArgumentException("VNDB 封面地址无效。", nameof(thumbnail));

        using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        download.CancelAfter(RequestTimeout);
        using var response = await httpClient.GetAsync(thumbnail, HttpCompletionOption.ResponseHeadersRead, download.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaxThumbnailBytes, download.Token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(download.Token).ConfigureAwait(false);
    }

    private static bool IsVndbThumbnail(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == "t.vndb.org"
        && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private static bool IsVisualNovelId(string? id) =>
        id is { Length: > 1 } && id[0] == 'v' && id.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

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

        return new VndbGame(entry.Id!, entry.Title!, original, chinese,
            developer.Length == 0 ? null : developer, date, rating, entry.Description,
            Uri.TryCreate(entry.Image?.Thumbnail, UriKind.Absolute, out var thumbnail) && IsVndbThumbnail(thumbnail)
                ? thumbnail : null);
    }
}

public sealed record VndbSearchResult(IReadOnlyList<VndbGame> Games, bool More);

internal sealed record VndbQuery(string[] Filters, string Fields, string Sort, int Results);
internal sealed record VndbPage(VndbEntry[]? Results, bool More);
internal sealed record VndbEntry(string? Id, string? Title, [property: JsonPropertyName("alttitle")] string? AltTitle,
    VndbTitle[]? Titles, VndbDeveloper[]? Developers, string? Released, double? Rating, string? Description, VndbImage? Image);
internal sealed record VndbImage(string? Thumbnail);
internal sealed record VndbTitle(string? Lang, string? Title, bool Main);
internal sealed record VndbDeveloper(string? Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(VndbQuery))]
[JsonSerializable(typeof(VndbPage))]
[JsonSerializable(typeof(VndbGame))]
internal partial class VndbJsonContext : JsonSerializerContext;
