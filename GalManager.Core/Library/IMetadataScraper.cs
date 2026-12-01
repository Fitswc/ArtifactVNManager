using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GalManager.Core.Library;

public interface IMetadataScraper
{
    string Id { get; }
    string Name { get; }
    Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken);
    Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken);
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
    Uri? CoverOriginal = null)
{
    public static ScrapedGame FromVndb(VndbGame game) => new("vndb", game.Id, game.Title, game.OriginalTitle,
        game.ChineseTitle, game.Developer, game.ReleaseDate, game.Rating, game.Description,
        game.CoverThumbnail, game.CoverOriginal);

    public VndbGame ToVndbGame() => new(Id, Title, OriginalTitle, ChineseTitle, Developer, ReleaseDate, Rating,
        Description, CoverThumbnail, CoverOriginal);
}

public sealed record VndbPlayState(string? Status, double? Rating);
