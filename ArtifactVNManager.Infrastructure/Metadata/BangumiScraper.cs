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
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Metadata;

public sealed class BangumiScraper(HttpClient client) : IMetadataScraperWithDetails
{
    private const int PageSize = 30;
    private const string ApiOrigin = "https://api.bgm.tv";
    private static readonly Uri SearchEndpoint = new($"{ApiOrigin}/v0/search/subjects?limit={PageSize}");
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
            .Select(ToGame).ToArray();
        return new(games, page.Total > page.Data.Length);
    }

    public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken)
    {
        if (!IsImage(address) && !IsCoverEndpoint(address))
            throw new ArgumentException("Bangumi 图片地址无效。", nameof(address));
        return ScraperHttp.DownloadImageAsync(client, address, original, cancellationToken, IsImage);
    }

    public async Task<GameCharacter[]> ReadCharactersAsync(string subjectId, CancellationToken cancellationToken)
    {
        if (!int.TryParse(subjectId, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0)
            return [];

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(ScraperHttp.Timeout);
        using var response = await client.GetAsync(new Uri($"{ApiOrigin}/v0/subjects/{id}/characters"), request.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, request.Token).ConfigureAwait(false);
        var characters = await response.Content.ReadFromJsonAsync(BangumiJsonContext.Default.BangumiCharacterArray,
            request.Token).ConfigureAwait(false);
        return characters is null
            ? []
            : [.. characters.Select((character, index) => ToCharacter(character, index)).OfType<GameCharacter>()];
    }

    public async Task<ScrapedGame> ReadDetailsAsync(ScrapedGame game, CancellationToken cancellationToken)
    {
        var characters = await ReadCharactersAsync(game.Id, cancellationToken).ConfigureAwait(false);
        return game with
        {
            Details = (game.Details ?? new ScrapedGameDetails()) with
            {
                Characters = characters,
                BangumiId = game.Id
            }
        };
    }

    private static GameCharacter? ToCharacter(BangumiCharacter character, int index)
    {
        string? name = Clean(character.Name);
        if (name is null)
            return null;

        var actor = character.Actors?.FirstOrDefault(candidate => Clean(candidate.Name) is not null);
        return new GameCharacter(name, Clean(actor?.Name), character.Id, actor?.Id, index,
            ParseImage(character.Images?.Medium) ?? ParseImage(character.Images?.Small)
            ?? ParseImage(character.Images?.Grid));
    }

    private ScrapedGame ToGame(BangumiSubject subject)
    {
        string id = subject.Id.ToString(CultureInfo.InvariantCulture);
        var thumbnail = ParseImage(subject.Images?.Common) ?? ParseImage(subject.Images?.Small) ?? ParseImage(subject.Images?.Grid);
        var original = ParseImage(subject.Images?.Large) ?? ParseImage(subject.Images?.Medium);
        if (thumbnail is null && original is null)
            original = CoverAddress(id);

        var tags = GameTags.Combine(subject.Tags?.Select(tag => tag.Name), subject.MetaTags);
        return new ScrapedGame(Id, id, subject.Name!, subject.Name, Clean(subject.NameCn), ReadDeveloper(subject.Infobox),
            GameReleaseDate.GetYear(subject.Date) is not null ? subject.Date : null,
            subject.Rating?.Score is > 0 and <= 10 ? subject.Rating.Score : null, Clean(subject.Summary), thumbnail, original,
            tags.Length > 0 ? new ScrapedGameDetails(Tags: tags) : null);
    }

    public static Uri? CoverAddress(string id) =>
        int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int subjectId) && subjectId > 0
            ? new Uri($"{ApiOrigin}/v0/subjects/{id}/image?type=large")
            : null;

    private static Uri? ParseImage(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var url) && IsImage(url) ? url : null;

    private static bool IsImage(Uri url) => IsHttps(url) && url.IdnHost == "lain.bgm.tv"
        && url.AbsolutePath != "/img/no_icon_subject.png";

    private static bool IsCoverEndpoint(Uri url) => IsHttps(url) && url.IdnHost == "api.bgm.tv"
        && url.AbsolutePath.Split('/') is ["", "v0", "subjects", var id, "image"]
        && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int subjectId) && subjectId > 0
        && url.Query == "?type=large";

    private static bool IsHttps(Uri url) => ScraperHttp.IsWebAddress(url) && url.Scheme == "https" && url.IsDefaultPort;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ReadDeveloper(BangumiInfobox[]? infobox)
    {
        var developer = infobox?.FirstOrDefault(item => item.Key is "开发" or "开发商" or "游戏开发" or "開発元" or "開発");
        var value = developer?.Value ?? default;
        if (value.ValueKind == JsonValueKind.String)
            return Clean(value.GetString());
        if (value.ValueKind != JsonValueKind.Array)
            return null;

        string[] names = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("v", out var name) && name.ValueKind == JsonValueKind.String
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
    BangumiInfobox[]? Infobox,
    BangumiTag[]? Tags,
    [property: JsonPropertyName("meta_tags")]
    string[]? MetaTags);

internal sealed record BangumiTag(string? Name);

internal sealed record BangumiCharacter(
    int Id,
    string? Name,
    string? Relation,
    BangumiImages? Images,
    BangumiActor[]? Actors);

internal sealed record BangumiActor(int Id, string? Name, BangumiImages? Images);

internal sealed record BangumiRating(double Score);

internal sealed record BangumiImages(string? Common, string? Small, string? Large, string? Medium, string? Grid);

internal sealed record BangumiInfobox(string Key, JsonElement Value);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BangumiQuery))]
[JsonSerializable(typeof(BangumiPage))]
[JsonSerializable(typeof(BangumiCharacter[]))]
internal partial class BangumiJsonContext : JsonSerializerContext;
