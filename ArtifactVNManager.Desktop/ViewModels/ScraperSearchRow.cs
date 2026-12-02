using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

internal sealed class ScraperSearchRow : ObservableObject
{
    internal ScraperSearchRow(IMetadataScraper scraper, ScrapedGame game)
    {
        Scraper = scraper;
        Game = game;
        CoverThumbnailLoader = CreateCoverLoader(game);
    }

    public IMetadataScraper Scraper { get; }
    public ScrapedGame Game { get; }
    public Func<int, CancellationTokenSource, Task<Bitmap?>>? CoverThumbnailLoader { get; private set; }
    internal ScrapedGame? LoadedDetails { get; private set; }
    internal ScrapedGame Metadata => LoadedDetails ?? Game;
    public string Title => Game.ChineseTitle ?? Game.Title;
    public string Source => $"{Scraper.Name} · {Game.Id}";
    public string? AlternateTitle => Game.OriginalTitle != Title ? Game.OriginalTitle : null;
    public bool HasAlternateTitle => !string.IsNullOrWhiteSpace(AlternateTitle);
    public string Developer => Game.Developer ?? "暂无记录";
    public string ReleaseDate => Game.ReleaseDate ?? "暂无记录";
    public string Rating => Game.Rating?.ToString("0.0", CultureInfo.CurrentCulture) ?? "—";

    internal bool ApplyDetails(ScrapedGame details)
    {
        var previous = Metadata;
        LoadedDetails = details;
        if (previous.CoverThumbnail == details.CoverThumbnail && previous.CoverOriginal == details.CoverOriginal)
            return false;

        CoverThumbnailLoader = CreateCoverLoader(details);
        OnPropertyChanged(nameof(CoverThumbnailLoader));
        return true;
    }

    private Func<int, CancellationTokenSource, Task<Bitmap?>>? CreateCoverLoader(ScrapedGame metadata) =>
        (metadata.CoverThumbnail ?? metadata.CoverOriginal) is not null
            ? async (width, request) => (await ScraperCover.LoadAsync(Scraper, metadata, width, request.Token))?.Preview
            : null;
}
