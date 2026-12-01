using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Library;

namespace GalManager.ViewModels;

internal sealed class ScraperSearchRow(IMetadataScraper scraper, ScrapedGame game)
{
    public IMetadataScraper Scraper { get; } = scraper;
    public ScrapedGame Game { get; } = game;
    public Func<CancellationTokenSource, Task<byte[]>>? CoverThumbnailLoader { get; } = (game.CoverThumbnail ?? game.CoverOriginal) is { } address
        ? request => scraper.DownloadImageAsync(address, original: game.CoverThumbnail is null, request.Token)
        : null;
    public string Title => Game.ChineseTitle ?? Game.Title;
    public string Source => $"{Scraper.Name} · {Game.Id}";
    public string? AlternateTitle => Game.OriginalTitle != Title ? Game.OriginalTitle : null;
    public bool HasAlternateTitle => !string.IsNullOrWhiteSpace(AlternateTitle);
    public string Developer => Game.Developer ?? "暂无记录";
    public string ReleaseDate => Game.ReleaseDate ?? "暂无记录";
    public string Rating => Game.Rating?.ToString("0.0", CultureInfo.CurrentCulture) ?? "—";
    public string Description => string.IsNullOrWhiteSpace(Game.Description) ? "暂无简介。" : Game.Description;
}
