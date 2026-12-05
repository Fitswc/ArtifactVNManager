using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Views;

namespace ArtifactVNManager.ViewModels;

internal sealed class ScraperSearchRow : ObservableObject
{
    private readonly Func<ScraperSearchRow, CancellationTokenSource, Task<ScrapedGame>>? _readThumbnailDetails;
    private readonly Func<Func<Task<Bitmap?>>, Task<Bitmap?>>? _trackThumbnailLoad;
    private readonly ArtworkPreviewSession? _previews;
    private bool _isBatchMatch;
    private string? _translatedDescription;

    internal ScraperSearchRow(IMetadataScraper scraper, ScrapedGame game,
        Func<ScraperSearchRow, CancellationTokenSource, Task<ScrapedGame>>? readThumbnailDetails = null,
        Func<Func<Task<Bitmap?>>, Task<Bitmap?>>? trackThumbnailLoad = null,
        ArtworkPreviewSession? previews = null)
    {
        Scraper = scraper;
        Game = Clean(game);
        _readThumbnailDetails = scraper is IMetadataScraperWithDetails ? readThumbnailDetails : null;
        _trackThumbnailLoad = trackThumbnailLoad;
        _previews = previews;
        CoverThumbnailLoader = CreateCoverLoader(game);
    }

    public IMetadataScraper Scraper { get; }
    public ScrapedGame Game { get; }
    public Func<int, CancellationTokenSource, Task<Bitmap?>>? CoverThumbnailLoader { get; private set; }
    internal ScrapedGame? LoadedDetails { get; private set; }
    internal ScraperCoverSource? PreviewedCover { get; private set; }
    internal ScrapedGame Metadata => _translatedDescription is null
        ? LoadedDetails ?? Game
        : (LoadedDetails ?? Game) with { Description = _translatedDescription };

    // 刮削结果在进入行时清洗一次，后续预览、保存都复用。
    private static ScrapedGame Clean(ScrapedGame game) =>
        DescriptionText.Clean(game.Description) is { } description && description != game.Description
            ? game with { Description = description }
            : game;

    // 翻译后的简介覆盖刮削值；保存、详情页与后续步骤都读 Metadata。
    internal void OverrideDescription(string? text) => _translatedDescription = DescriptionText.Clean(text);

    internal bool HasTranslatedDescription => _translatedDescription is not null;
    public string Title => Game.ChineseTitle ?? Game.Title;
    public string Source => $"{Scraper.Name} · {Game.Id}";
    public string? AlternateTitle => Game.OriginalTitle != Title ? Game.OriginalTitle : null;
    public bool HasAlternateTitle => !string.IsNullOrWhiteSpace(AlternateTitle);
    public string Developer => Game.Developer ?? "暂无记录";
    public string ReleaseDate => Game.ReleaseDate ?? "暂无记录";
    public string Rating => Game.Rating?.ToString("0.0", CultureInfo.CurrentCulture) ?? "—";

    public bool IsBatchMatch
    {
        get => _isBatchMatch;
        set => SetProperty(ref _isBatchMatch, value);
    }

    internal bool ApplyDetails(ScrapedGame details)
    {
        _translatedDescription = null;
        details = Clean(details);
        var previous = Metadata;
        LoadedDetails = details;
        if (ScraperCover.HasSameAddresses(previous, details))
            return false;

        PreviewedCover = null;
        CoverThumbnailLoader = CreateCoverLoader(details);
        OnPropertyChanged(nameof(CoverThumbnailLoader));
        return true;
    }

    private Func<int, CancellationTokenSource, Task<Bitmap?>>? CreateCoverLoader(ScrapedGame metadata) =>
        ScraperCover.HasAddress(metadata) || _readThumbnailDetails is not null
            ? (width, request) => LoadVisibleCoverAsync(metadata, width, request)
            : null;

    private async Task<Bitmap?> LoadVisibleCoverAsync(ScrapedGame metadata, int width, CancellationTokenSource request)
    {
        await Task.Delay(60, request.Token);
        return _trackThumbnailLoad is null
            ? await LoadCoverThumbnailAsync(metadata, width, request)
            : await _trackThumbnailLoad(() => LoadCoverThumbnailAsync(metadata, width, request));
    }

    private async Task<Bitmap?> LoadCoverThumbnailAsync(ScrapedGame metadata, int width, CancellationTokenSource request)
    {
        var current = LoadedDetails ?? metadata;
        Func<ScraperCoverSource, CancellationToken, Task<byte[]>>? download = _previews is null ? null : ReadPreviewBytesAsync;
        var cover = await ScraperCover.LoadAsync(Scraper, current, width, request.Token, selected: PreviewedCover,
            download: download);
        if (cover is null && _readThumbnailDetails is not null && LoadedDetails is null && PreviewedCover is null)
        {
            var details = await _readThumbnailDetails(this, request);
            request.Token.ThrowIfCancellationRequested();
            LoadedDetails = details;
            if (!ScraperCover.HasSameAddresses(current, details))
                cover = await ScraperCover.LoadAsync(Scraper, details, width, request.Token, download: download);
        }

        if (cover is not { } loaded)
            return null;

        if (request.IsCancellationRequested)
        {
            loaded.Preview.Dispose();
            return null;
        }

        PreviewedCover = loaded.Source;
        return loaded.Preview;
    }

    private Task<byte[]> ReadPreviewBytesAsync(ScraperCoverSource image, CancellationToken token) =>
        _previews!.GetBytesAsync(Scraper, image, token);
}
