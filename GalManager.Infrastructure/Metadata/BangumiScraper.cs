using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Library;

namespace GalManager.Infrastructure.Metadata;

public sealed class BangumiScraper(HttpClient client) : IMetadataScraper
{
    private const int PageSize = 30;
    private static readonly Uri SearchEndpoint = new($"https://api.bgm.tv/v0/search/subjects?limit={PageSize}");

    public BangumiScraper() : this(ScraperHttp.Client)
    {
    }

    public string Id => "bangumi";
    public string Name => "Bangumi";

    public async Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(ScraperHttp.Timeout);
        using var message = new HttpRequestMessage(HttpMethod.Post, SearchEndpoint)
        {
            Content = JsonContent.Create(new BangumiQuery(title.Trim(), "match", new BangumiFilter([4])),
                BangumiJsonContext.Default.BangumiQuery)
        };
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, request.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, request.Token).ConfigureAwait(false);
        var page = await response.Content.ReadFromJsonAsync(BangumiJsonContext.Default.BangumiPage, request.Token)
            .ConfigureAwait(false);
        if (page?.Data is null)
            throw new InvalidDataException("Bangumi 返回的数据缺少搜索结果。");

        var games = page.Data.Where(subject => subject.Type == 4 && subject.Id > 0 && !string.IsNullOrWhiteSpace(subject.Name))
            .Select(subject => new ScrapedGame(Id, subject.Id.ToString(CultureInfo.InvariantCulture), subject.Name!,
                subject.Name, Clean(subject.NameCn), ReadDeveloper(subject.Infobox),
                GameReleaseDate.GetYear(subject.Date) is not null ? subject.Date : null,
                subject.Rating?.Score is > 0 and <= 10 ? subject.Rating.Score : null, Clean(subject.Summary),
                ParseImage(subject.Images?.Common ?? subject.Images?.Small), ParseImage(subject.Images?.Large)))
            .ToArray();
        return new(games, page.Total > page.Data.Length);
    }

    public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken)
    {
        if (!IsImage(address))
            throw new ArgumentException("Bangumi 图片地址无效。", nameof(address));
        return ScraperHttp.DownloadImageAsync(client, address, original, cancellationToken);
    }

    private static Uri? ParseImage(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var url) && IsImage(url) ? url : null;

    private static bool IsImage(Uri url) => ScraperHttp.IsWebAddress(url) && url.Scheme == "https"
        && url.IdnHost == "lain.bgm.tv" && url.IsDefaultPort;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ReadDeveloper(BangumiInfobox[]? infobox)
    {
        var entry = infobox?.FirstOrDefault(item => item.Key is "开发" or "开发商" or "游戏开发" or "開発元" or "開発");
        if (entry?.Value.ValueKind == JsonValueKind.String)
            return Clean(entry.Value.GetString());
        if (entry?.Value.ValueKind != JsonValueKind.Array)
            return null;

        var names = entry.Value.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.Object
                && value.TryGetProperty("v", out var name) && name.ValueKind == JsonValueKind.String
                    ? Clean(name.GetString()) : null)
            .OfType<string>().Distinct().ToArray();
        return names.Length == 0 ? null : string.Join("、", names);
    }
}

internal sealed record BangumiQuery(string Keyword, string Sort, BangumiFilter Filter);

internal sealed record BangumiFilter(int[] Type);

internal sealed record BangumiPage(BangumiSubject[]? Data, int Total);

internal sealed record BangumiSubject(
    int Id,
    int Type,
    string? Name,
    [property: JsonPropertyName("name_cn")]
    string? NameCn,
    string? Date,
    string? Summary,
    BangumiRating? Rating,
    BangumiImages? Images,
    BangumiInfobox[]? Infobox);

internal sealed record BangumiRating(double Score);

internal sealed record BangumiImages(string? Common, string? Small, string? Large);

internal sealed record BangumiInfobox(string Key, JsonElement Value);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BangumiQuery))]
[JsonSerializable(typeof(BangumiPage))]
internal partial class BangumiJsonContext : JsonSerializerContext;
