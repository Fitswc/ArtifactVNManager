using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Core.Library;

public interface IMetadataScraper
{
    string Id { get; }
    string Name { get; }
    Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken);
    Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken);
}

public interface IMetadataScraperWithDetails : IMetadataScraper
{
    Task<ScrapedGame> ReadDetailsAsync(ScrapedGame game, CancellationToken cancellationToken);
}

public sealed record ScraperSearchResult(IReadOnlyList<ScrapedGame> Games, bool More = false);

public sealed record ScrapedGame(
    string SourceId,
    string Id,
    string Title,
    string? OriginalTitle = null,
    string? ChineseTitle = null,
    string? Developer = null,
    string? ReleaseDate = null,
    double? Rating = null,
    string? Description = null,
    Uri? CoverThumbnail = null,
    Uri? CoverOriginal = null,
    ScrapedGameDetails? Details = null)
{
    public string? VndbId => SourceId == "vndb" ? Id : Details?.VndbId;

    public static ScrapedGame FromVndb(VndbGame game) => new("vndb", game.Id, game.Title, game.OriginalTitle,
        game.ChineseTitle, game.Developer, game.ReleaseDate, game.Rating, game.Description,
        game.CoverThumbnail, game.CoverOriginal, game.Details);

    public VndbGame ToVndbGame() => new(Id, Title, OriginalTitle, ChineseTitle, Developer, ReleaseDate, Rating,
        Description, CoverThumbnail, CoverOriginal, Details);
}

public sealed record ScrapedGameDetails(
    string[]? Tags = null,
    int? LengthMinutes = null,
    GameCharacter[]? Characters = null,
    string[]? VoiceStaff = null,
    string? VndbId = null,
    string? YmgalId = null,
    string? BangumiId = null,
    string? YmgalTitle = null,
    double? VndbRating = null,
    double? BangumiRating = null,
    double? YmgalRating = null,
    Uri? AlternateCoverThumbnail = null,
    Uri? AlternateCoverOriginal = null,
    string[]? Aliases = null,
    string? SteamAppId = null);

public sealed record GameCharacter(
    string Name,
    string? VoiceActor,
    long? Id = null,
    long? VoiceActorId = null,
    int? Position = null,
    Uri? Image = null);

public sealed record VndbPlayState(string? Status, double? Rating);
