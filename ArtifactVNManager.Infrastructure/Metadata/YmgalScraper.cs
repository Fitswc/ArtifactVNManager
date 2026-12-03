using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Metadata;

public sealed class YmgalScraper(HttpClient client) : IMetadataScraperWithDetails
{
    public const string SourceId = "ymgal";

    private const string Origin = "https://www.ymgal.games";

    // Public client credentials published in the YMGalgame developer documentation.
    private const string TokenEndpoint = Origin + "/oauth/token?grant_type=client_credentials&client_id=ymgal&client_secret=luna0327&scope=public";
    private const string SearchEndpoint = Origin + "/open/archive/search-game?mode=list&pageNum=1&pageSize=20&keyword=";
    private const string DetailEndpoint = Origin + "/open/archive?gid=";
    private readonly SemaphoreSlim _tokenGate = new(1);
    private YmgalToken? _accessToken;

    public YmgalScraper() : this(ScraperHttp.Client)
    {
    }

    public string Id => SourceId;
    public string Name => "月幕Gal";

    public async Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var page = await ReadArchiveAsync(SearchEndpoint + Uri.EscapeDataString(title.Trim()),
            YmgalJsonContext.Default.YmgalResponseYmgalSearchPage, cancellationToken).ConfigureAwait(false);
        if (page.Result is null)
            throw new InvalidDataException("月幕Gal 返回的数据缺少搜索结果。");

        return new ScraperSearchResult([.. page.Result.Select(ToGame).OfType<ScrapedGame>()], page.HasNext);
    }

    public async Task<ScrapedGame> ReadDetailsAsync(ScrapedGame game, CancellationToken cancellationToken)
    {
        if (game.SourceId != Id || !long.TryParse(game.Id, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            || id <= 0)
            throw new ArgumentException("月幕Gal 游戏 ID 无效。", nameof(game));

        var detail = await ReadArchiveAsync(DetailEndpoint + id.ToString(CultureInfo.InvariantCulture),
            YmgalJsonContext.Default.YmgalResponseYmgalDetails, cancellationToken).ConfigureAwait(false);
        if (detail.Game is not { } archive || archive.Gid != id)
            throw new InvalidDataException("月幕Gal 返回的档案与所选游戏不匹配。");
        var cover = ParseCover(archive.MainImg);
        var characters = (archive.Characters ?? []).Select(character =>
        {
            var entry = detail.CidMapping?.GetValueOrDefault(character.Cid.ToString(CultureInfo.InvariantCulture));
            return Clean(entry?.Name) is { } name
                ? new GameCharacter(name, NameOf(detail.PidMapping, character.CvId), character.Cid, character.CvId,
                    character.CharacterPosition, ParseCover(entry?.MainImg))
                : null;
        }).OfType<GameCharacter>().ToArray();
        string[] voiceStaff = (archive.Staff ?? []).Where(staff => IsVoiceRole(staff.JobName))
            .Select(staff => Clean(staff.EmpName) ?? NameOf(detail.PidMapping, staff.Pid))
            .Concat(characters.Select(character => character.VoiceActor)).OfType<string>().Distinct().ToArray();
        return game with
        {
            Description = Clean(archive.Introduction),
            ChineseTitle = Clean(archive.ChineseName) ?? game.ChineseTitle,
            Rating = ReadRating(archive.Score) ?? game.Rating,
            CoverThumbnail = cover ?? game.CoverThumbnail,
            CoverOriginal = cover ?? game.CoverOriginal,
            Details = new ScrapedGameDetails(Tags: Clean(archive.TypeDesc) is { } genre ? [genre] : null,
                Characters: characters, VoiceStaff: voiceStaff)
        };
    }

    private static bool IsVoiceRole(string? job) => job is not null
        && (job.Contains("声优") || job.Contains("聲優") || job.Contains("声優") || job.Contains("配音")
            || string.Equals(job.Trim(), "CV", StringComparison.OrdinalIgnoreCase));

    private static string? NameOf(Dictionary<string, YmgalNamedArchive>? names, long? id) =>
        id is { } key && names?.GetValueOrDefault(key.ToString(CultureInfo.InvariantCulture)) is { } archive
            ? Clean(archive.Name) : null;

    public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken)
    {
        if (!IsCover(address))
            throw new ArgumentException("月幕Gal 图片地址无效。", nameof(address));
        return ScraperHttp.DownloadImageAsync(client, address, original, cancellationToken, IsCover);
    }

    private ScrapedGame? ToGame(YmgalSearchEntry? item)
    {
        if (item is not { Id: > 0 } || Clean(item.Name) is not { } title)
            return null;

        var cover = ParseCover(item.MainImg);
        return new ScrapedGame(Id, item.Id.ToString(CultureInfo.InvariantCulture), title, title, Clean(item.ChineseName),
            Clean(item.OrgName), GameReleaseDate.GetYear(item.ReleaseDate) is not null ? item.ReleaseDate : null,
            ReadRating(item.Score), CoverThumbnail: cover, CoverOriginal: cover);
    }

    private static double? ReadRating(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double score)
        && score is > 0 and <= 10 ? score : null;

    private static bool IsCover(Uri address) => ScraperHttp.IsWebAddress(address) && address.Scheme == "https"
        && address.IsDefaultPort && address.IdnHost is "cdn.ymgal.games" or "store.ymgal.games";

    private static Uri? ParseCover(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || !ScraperHttp.IsWebAddress(address)
            || !address.IsDefaultPort)
            return null;
        if (address.IdnHost == "store.dev-ymgal.com" && address.AbsolutePath.StartsWith("/archive/main/", StringComparison.Ordinal))
            return new UriBuilder(address) { Scheme = "https", Host = "cdn.ymgal.games", Port = -1 }.Uri;
        if (address.Scheme == "http")
            address = new UriBuilder(address) { Scheme = "https", Port = -1 }.Uri;
        return IsCover(address) ? address : null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<T> ReadArchiveAsync<T>(string address, JsonTypeInfo<YmgalResponse<T>> jsonType,
        CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(ScraperHttp.Timeout);
        YmgalToken? rejected = null;
        while (true)
        {
            var token = await GetAccessTokenAsync(rejected, request.Token).ConfigureAwait(false);
            using var message = new HttpRequestMessage(HttpMethod.Get, address);
            message.Headers.Accept.ParseAdd("application/json;charset=utf-8");
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            message.Headers.Add("version", "1");
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, request.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Unauthorized && rejected is null)
            {
                rejected = token;
                continue;
            }

            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, request.Token).ConfigureAwait(false);
            var result = await response.Content.ReadFromJsonAsync(jsonType, request.Token).ConfigureAwait(false);
            if (result is { Code: 429 })
                throw new HttpRequestException("月幕Gal 请求过于频繁。", null, HttpStatusCode.TooManyRequests);
            if (result is not { Success: true, Code: 0, Data: { } data })
                throw new InvalidDataException($"月幕Gal 档案查询失败（{result?.Code}）。{result?.Msg}");
            return data;
        }
    }

    private async Task<YmgalToken> GetAccessTokenAsync(YmgalToken? rejected, CancellationToken cancellationToken)
    {
        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_accessToken is { } current && !ReferenceEquals(current, rejected))
                return current;

            _accessToken = null;
            using var response = await client.GetAsync(TokenEndpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(ScraperHttp.MaxJsonBytes, cancellationToken).ConfigureAwait(false);
            var token = await response.Content.ReadFromJsonAsync(YmgalJsonContext.Default.YmgalToken, cancellationToken)
                .ConfigureAwait(false);
            if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
                throw new InvalidDataException("月幕Gal 返回的数据缺少访问令牌。");

            _accessToken = token;
            return token;
        }
        finally
        {
            _tokenGate.Release();
        }
    }
}

internal sealed record YmgalToken(
    [property: JsonPropertyName("access_token")]
    string? AccessToken);

internal sealed record YmgalResponse<T>(bool Success, int Code, string? Msg, T? Data);

internal sealed record YmgalSearchPage(YmgalSearchEntry?[]? Result, bool HasNext);

internal sealed record YmgalSearchEntry(
    long Id,
    string? Name,
    string? ChineseName,
    string? OrgName,
    string? ReleaseDate,
    string? Score,
    string? MainImg);

internal sealed record YmgalDetails(
    YmgalGameArchive? Game,
    Dictionary<string, YmgalNamedArchive>? CidMapping,
    Dictionary<string, YmgalNamedArchive>? PidMapping);

internal sealed record YmgalGameArchive(
    long Gid,
    string? Introduction,
    string? MainImg,
    string? ChineseName,
    string? Score,
    string? TypeDesc,
    YmgalCharacter[]? Characters,
    YmgalStaff[]? Staff);

internal sealed record YmgalCharacter(long Cid, long? CvId, int? CharacterPosition);

internal sealed record YmgalStaff(long? Pid, string? JobName, string? EmpName);

internal sealed record YmgalNamedArchive(string? Name, string? MainImg);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(YmgalToken))]
[JsonSerializable(typeof(YmgalResponse<YmgalSearchPage>))]
[JsonSerializable(typeof(YmgalResponse<YmgalDetails>))]
internal partial class YmgalJsonContext : JsonSerializerContext;
