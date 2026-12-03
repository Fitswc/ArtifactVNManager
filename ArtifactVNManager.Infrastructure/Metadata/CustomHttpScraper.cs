using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Metadata;

internal sealed class CustomHttpScraper : IMetadataScraper
{
    private const string QueryPlaceholder = "{query}";
    private const int MaximumResults = 30;
    private readonly ScraperSourceSettings _settings;
    private readonly HttpClient _client;
    private readonly string _template;
    private readonly Uri _origin;
    private readonly ScraperFieldMappings _fields;

    internal CustomHttpScraper(ScraperSourceSettings settings, HttpClient? client = null)
    {
        _settings = settings;
        _client = client ?? ScraperHttp.Client;
        _template = settings.SearchUrl?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(settings.Name) || settings.Fields is not { } fields
            || string.IsNullOrWhiteSpace(fields.Id) || string.IsNullOrWhiteSpace(fields.Title)
            || !_template.Contains(QueryPlaceholder, StringComparison.Ordinal)
            || !Uri.TryCreate(_template, UriKind.Absolute, out var url) || !ScraperHttp.IsWebAddress(url)
            || url.Fragment.Length != 0 || !url.PathAndQuery.Contains("%7Bquery%7D", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"刮削源 {settings.Id} 的名称、字段映射或搜索地址配置无效。");

        _fields = fields;
        _origin = url;
    }

    public string Id => _settings.Id!;
    public string Name => _settings.Name!.Trim();

    public async Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var address = new Uri(_template.Replace(QueryPlaceholder, Uri.EscapeDataString(title.Trim()), StringComparison.Ordinal));
        if (!IsSameOrigin(address))
            throw new InvalidDataException("自定义搜索地址的域名已更改。");

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(ScraperHttp.Timeout);
        using var response = await _client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, request.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, request.Token).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(request.Token).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: request.Token).ConfigureAwait(false);

        var results = At(json.RootElement, _settings.ResultsPath);
        if (results.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("自定义来源的 resultsPath 必须指向 JSON 数组。");

        var games = new List<ScrapedGame>();
        foreach (var result in results.EnumerateArray())
        {
            string? id = ReadText(result, _fields.Id, allowNumber: true);
            string? name = ReadText(result, _fields.Title);
            if (id is null || name is null)
                continue;
            if (games.Count == MaximumResults)
                return new ScraperSearchResult(games, More: true);

            var date = ReadText(result, _fields.ReleaseDate);
            double? rating = double.TryParse(ReadText(result, _fields.Rating, allowNumber: true), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double score) && score is >= 0 and <= 10 ? score : null;
            var tagValues = ReadField(result, _fields.Tags);
            var tags = tagValues.ValueKind == JsonValueKind.Array
                ? GameTags.Combine(tagValues.EnumerateArray().Select(tag => tag.ValueKind == JsonValueKind.String ? tag.GetString() : null))
                : [];
            games.Add(new ScrapedGame(Id, id, name, ReadText(result, _fields.OriginalTitle),
                ReadText(result, _fields.ChineseTitle), ReadText(result, _fields.Developer),
                GameReleaseDate.GetYear(date) is not null ? date : null, rating, ReadText(result, _fields.Description),
                ReadImage(result, _fields.CoverThumbnail, address), ReadImage(result, _fields.CoverOriginal, address),
                tags.Length > 0 ? new ScrapedGameDetails(Tags: tags) : null));
        }
        return new ScraperSearchResult(games);
    }

    public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken)
    {
        if (!IsSameOrigin(address))
            throw new ArgumentException("自定义来源的图片必须与搜索接口同源。", nameof(address));
        return ScraperHttp.DownloadImageAsync(_client, address, original, cancellationToken);
    }

    private Uri? ReadImage(JsonElement result, string? path, Uri searchAddress) =>
        ReadText(result, path) is { } text && Uri.TryCreate(searchAddress, text, out var image) && IsSameOrigin(image)
            ? image : null;

    private bool IsSameOrigin(Uri address) => ScraperHttp.IsWebAddress(address)
        && address.Scheme == _origin.Scheme && address.IdnHost == _origin.IdnHost && address.Port == _origin.Port;

    private static string? ReadText(JsonElement result, string? path, bool allowNumber = false)
    {
        var value = ReadField(result, path);
        string? text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number when allowNumber => value.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    // 空字段映射表示省略该字段。空 resultsPath 则表示使用响应根节点，参见 docs/scrapers.md。
    private static JsonElement ReadField(JsonElement result, string? path) =>
        string.IsNullOrEmpty(path) ? default : At(result, path);

    private static JsonElement At(JsonElement value, string? path)
    {
        if (string.IsNullOrEmpty(path))
            return value;
        foreach (var name in path.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value))
                return default;
        }
        return value;
    }
}
