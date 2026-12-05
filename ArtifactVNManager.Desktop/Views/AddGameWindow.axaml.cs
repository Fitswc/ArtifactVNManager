using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.Views;

public partial class AddGameWindow : WorkWindow
{
    private readonly MainViewModel? _library;
    private readonly string? _targetGameId;
    private readonly bool _targetHasOpeningVideo;
    private bool IsUpdating => _targetGameId is not null;
    internal string? SavedGameId { get; private set; }
    private byte[]? _coverBytes;
    private CancellationTokenSource? _searchRequest;
    private CancellationTokenSource? _detailsRequest;
    private CancellationTokenSource? _translationRequest;
    private Task _translationLoad = Task.CompletedTask;
    private Task _detailsLoad = Task.CompletedTask;
    private CancellationTokenSource? _coverRequest;
    private CancellationTokenSource? _galleryRequest;
    private string? _executablePath;
    private string? _resultsQuery;
    private bool _enteredSearch;
    private bool _saving;
    private bool _closed;
    private readonly CancellationTokenSource _previewLifetime = new();
    private readonly ArtworkPreviewSession _artworkPreviews;

    public AddGameWindow()
    {
        InitializeComponent();
        _artworkPreviews = new ArtworkPreviewSession(_previewLifetime.Token);
        SetValue(RemoteArtworkThumbnail.PreviewCacheProperty, _artworkPreviews.Bitmaps);
        PathStep.Owner = this;
        SearchStep.Owner = this;
        SearchStep.PreviewPane.Owner = this;
        SearchStep.PreviewPane.Gallery.Owner = this;
        OpeningVideoStep.Owner = this;
        PathStep.BrowseBundleButton.IsVisible = OperatingSystem.IsMacOS();
        Opened += async (_, _) =>
        {
            if (_batchOpeningGames is not null)
            {
                if (_library?.HomeOpeningVideoEnabled == true)
                    ShowBatchOpeningVideos();
                else
                    Close();
            }
            else if (IsUpdating)
            {
                SearchStep.SearchTitle.Focus();
                await SearchAsync();
            }
            else
            {
                PathStep.GamePath.Focus();
            }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            if (_library is not null)
                _library.PropertyChanged -= OnLibraryPropertyChanged;
            CancelSearch();
            ClearDetails();
            CancelTranslation();
            ClearCover();
            ClearGallery();
            CancelOpeningVideoSearch();
            CancelSteamTrailerCheck();
            _previewLifetime.Cancel();
            ClearValue(RemoteArtworkThumbnail.PreviewCacheProperty);
            _artworkPreviews.Clear();
            _previewLifetime.Dispose();
        };
    }

    internal AddGameWindow(MainViewModel library, IReadOnlyList<IMetadataScraper> sources, string? sourceWarning,
        GameCard? target = null) : this()
    {
        _library = library;
        _targetGameId = target?.Game.Id;
        _targetHasOpeningVideo = _targetGameId is not null && library.HasOpeningVideo(_targetGameId);
        SearchStep.SourceWarning.Text = sourceWarning;
        SearchStep.SourceWarning.IsVisible = sourceWarning is not null;
        SearchStep.SearchSource.ItemsSource = sources;
        SearchStep.SearchSource.SelectedItem = sources.FirstOrDefault(source => source.Id == target?.Game.ExternalSource)
            ?? (sources.Count > 0 ? sources[0] : null);
        if (target is not null)
        {
            Title = "搜索游戏信息";
            StepNumber.IsVisible = false;
            CancelButton.Content = "关闭";
            AddButton.Content = "应用到此游戏";
            SearchStep.SearchTitle.Text = target.Title;
            ShowStep(search: true);
        }
        SetSearchPrompt();
        library.PropertyChanged += OnLibraryPropertyChanged;
        UpdateActions();
    }

    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LibraryGames))
            UpdateActions();
        else if (e.PropertyName == nameof(MainViewModel.HomeOpeningVideoEnabled) && !_saving)
        {
            if (_library?.HomeOpeningVideoEnabled == false && OpeningVideoStep.IsVisible)
            {
                if (_batchOpeningGames is not null)
                    Close();
                else
                    LeaveOpeningVideoStep();
            }
            else
                UpdateActions();
        }
    }

    internal async void Browse(object? sender, RoutedEventArgs e) => await PickPathAsync(async () =>
    {
        var types = new FilePickerFileType("游戏启动文件")
        {
            Patterns = OperatingSystem.IsWindows() ? ["*.exe"] : ["*.sh", "*.app"]
        };
        return await StorageProvider.PickLocalFileAsync("选择游戏启动文件",
            OperatingSystem.IsWindows() ? [types] : [types, FilePickerFileTypes.All]);
    });

    internal async void BrowseBundle(object? sender, RoutedEventArgs e) =>
        await PickPathAsync(() => StorageProvider.PickLocalDirectoryAsync("选择 .app 应用"));

    private async Task PickPathAsync(Func<Task<string?>> pick)
    {
        try
        {
            if (await pick() is { } path && !_closed)
            {
                LocalGameExecutable.Validate(path);
                PathStep.GamePath.Text = path;
                PathStep.PathError.IsVisible = false;
                NextButton.Focus();
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or NotSupportedException)
        {
            ShowError(PathStep.PathError, error.Message);
        }
    }

    private async void Next(object? sender, RoutedEventArgs e)
    {
        string? path = PathStep.NotLocal.IsChecked == true ? null : PathStep.GamePath.Text?.Trim().Trim('"');
        try
        {
            if (PathStep.NotLocal.IsChecked != true)
                LocalGameExecutable.Validate(path);
        }
        catch (ArgumentException error)
        {
            ShowError(PathStep.PathError, error.Message);
            PathStep.GamePath.Focus();
            return;
        }

        PathStep.PathError.IsVisible = false;
        if (!_enteredSearch || !string.Equals(path, _executablePath, StringComparison.Ordinal))
        {
            _executablePath = path;
            _enteredSearch = true;
            ClearResults();
            SearchStep.SearchTitle.Text = path is null ? "" : Path.GetFileNameWithoutExtension(path);
        }

        ShowStep(search: true);
        if (SearchStep.SearchResults.SelectedItem is ScraperSearchRow row)
            ShowArtwork(row);
        SearchStep.SearchTitle.Focus();
        UpdateActions();
        if (_resultsQuery != CurrentTitle)
            await SearchAsync();
    }

    private void Back(object? sender, RoutedEventArgs e)
    {
        if (OpeningVideoStep.IsVisible)
        {
            LeaveOpeningVideoStep();
            return;
        }
        CancelSearch();
        ClearCover();
        ClearGallery();
        ShowStep(search: false);
        (PathStep.NotLocal.IsChecked == true ? (Control)PathStep.NotLocal : PathStep.GamePath).Focus();
    }

    private void ShowStep(bool search)
    {
        PathStep.IsVisible = NextButton.IsVisible = NextButton.IsDefault = !search;
        SearchStep.IsVisible = search;
        BackButton.IsVisible = ManualButton.IsVisible = search && !IsUpdating;
        AddButton.IsVisible = search;
        StepHeading.Text = IsUpdating ? "搜索游戏信息" : search ? "匹配游戏信息" : "选择游戏路径";
        StepNumber.Text = search ? "2 / 2" : "1 / 2";
        SaveError.IsVisible = false;
        if (WindowState != WindowState.Normal)
            WindowState = WindowState.Normal;
        CanResize = search;

        const double matchAspectRatio = 16.0 / 9.0;
        double width = search ? 1300 : 580;
        double height = search ? width / matchAspectRatio : 286;
        var screen = Screens.ScreenFromWindow(this);
        if (screen is not null)
        {
            var area = screen.WorkingArea;
            double scale = RenderScaling;
            width = Math.Min(width, area.Width / scale - 32);
            height = Math.Min(height, area.Height / scale - 44);
            if (search)
            {
                width = Math.Min(width, height * matchAspectRatio);
                height = width / matchAspectRatio;
            }
            Position = new PixelPoint(
                Math.Clamp(Position.X + (int)((Bounds.Width - width) * scale / 2), area.X, area.Right - (int)(width * scale)),
                Math.Clamp(Position.Y + (int)((Bounds.Height - height) * scale / 2), area.Y, area.Bottom - (int)(height * scale)));
        }
        MinWidth = Math.Min(search ? 680 : 480, width);
        MinHeight = Math.Min(search ? 460 : 286, height);
        Width = width;
        Height = height;
    }

    private string CurrentTitle => SearchStep.SearchTitle.Text?.Trim() ?? "";
    private IMetadataScraper? CurrentSource => SearchStep.SearchSource.SelectedItem as IMetadataScraper;

    internal void ChangeSearchSource(object? sender, SelectionChangedEventArgs e)
    {
        CancelSearch();
        ClearResults();
        SetSearchPrompt();
        UpdateActions();
    }

    private string ManualAddSuffix => IsUpdating ? "。" : "，或手动添加。";

    private void SetSearchPrompt() => SearchStep.SearchStatus.Text = CurrentSource is { } source
        ? $"输入标题后搜索 {source.Name}。"
        : IsUpdating ? "当前没有启用的刮削源。" : "当前没有启用的刮削源，可以手动添加游戏。";

    internal void ChangeSearchTitle(object? sender, TextChangedEventArgs e)
    {
        if (_searchRequest is null && _resultsQuery != CurrentTitle)
        {
            ClearResults();
            SetSearchPrompt();
        }
        UpdateActions();
    }

    internal async void SearchOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await SearchAsync();
    }

    internal async void Search(object? sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        string title = CurrentTitle;
        if (_closed || _saving || _library is null || CurrentSource is not { } scraper
            || _searchRequest is not null || title.Length == 0)
            return;

        using var request = new CancellationTokenSource();
        _searchRequest = request;
        ClearResults();
        SearchStep.SearchStatus.Text = $"正在搜索 {scraper.Name}…";
        UpdateActions();
        try
        {
            var result = await _library.SearchMetadataAsync(scraper, title, request);
            if (_searchRequest != request || _closed)
                return;

            _resultsQuery = title;
            SearchStep.SearchResults.ItemsSource = result.Games
                .Select(game => new ScraperSearchRow(scraper, game, previews: _artworkPreviews)).ToArray();
            SearchStep.SearchStatus.Text = result.Games.Count == 0
                ? "未找到匹配游戏。试试其他标题" + ManualAddSuffix
                : result.More ? $"显示前 {result.Games.Count} 条结果，可用更完整的标题缩小范围。"
                    : $"找到 {result.Games.Count} 条结果";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested || _closed)
        {
            if (_searchRequest == request)
                SearchStep.SearchStatus.Text = "搜索已取消。";
        }
        catch (OperationCanceledException)
        {
            if (_searchRequest == request)
                SearchStep.SearchStatus.Text = $"{scraper.Name} 查询超时，请重试。";
        }
        catch (HttpRequestException error)
        {
            if (_searchRequest == request)
                SearchStep.SearchStatus.Text = error.StatusCode == HttpStatusCode.TooManyRequests
                    ? $"{scraper.Name} 查询过于频繁，请稍后重试。"
                    : $"无法连接 {scraper.Name}，请重试{ManualAddSuffix}";
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException)
        {
            if (_searchRequest == request)
                SearchStep.SearchStatus.Text = $"无法读取 {scraper.Name} 的返回结果，请重试。";
        }
        finally
        {
            if (_searchRequest == request)
            {
                _searchRequest = null;
                UpdateActions();
                if (SearchStep.IsVisible)
                    SearchStep.SearchTitle.Focus();
            }
        }
    }

    private void ClearResults()
    {
        _resultsQuery = null;
        SearchStep.SearchResults.SelectedItem = null;
        SearchStep.SearchResults.ItemsSource = null;
    }

    private void CancelSearch()
    {
        var request = _searchRequest;
        _searchRequest = null;
        request?.Cancel();
        if (request is not null)
            SetSearchPrompt();
        UpdateActions();
    }

    internal void SelectResult(object? sender, SelectionChangedEventArgs e)
    {
        var row = SearchStep.SearchResults.SelectedItem as ScraperSearchRow;
        SearchStep.PreviewPane.Details.Content = row;
        SearchStep.PreviewPane.DetailsHint.IsVisible = row is null;
        SearchStep.PreviewPane.DetailsScroll.IsVisible = row is not null;
        SearchStep.PreviewPane.DetailsScroll.Offset = default;
        SaveError.IsVisible = false;
        ClearDetails();
        ShowArtwork(row);
        _detailsLoad = ShowDetailsAsync(row);
    }

    private async Task ShowDetailsAsync(ScraperSearchRow? row)
    {
        if (row is null)
        {
            SearchStep.PreviewPane.GameDescription.Text = null;
            CancelTranslation();
            UpdateActions();
            return;
        }

        ShowDescription(row, row.Metadata.Description, row.Metadata.Details);
        if (_closed || _library is null || row.Scraper is not IMetadataScraperWithDetails || row.LoadedDetails is not null)
        {
            UpdateActions();
            return;
        }

        using var request = new CancellationTokenSource();
        _detailsRequest = request;
        SearchStep.PreviewPane.GameDescription.Text = "正在读取简介…";
        UpdateActions();
        try
        {
            var metadata = await _library.ReadScraperDetailsAsync(row, request);
            if (_detailsRequest == request)
            {
                if (row.ApplyDetails(metadata))
                    _ = ShowCoverAsync(row);
                ShowDescription(row, metadata.Description ?? row.Game.Description, metadata.Details);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException
                                          or IOException or InvalidDataException or JsonException)
        {
            if (_detailsRequest == request)
                SearchStep.PreviewPane.GameDescription.Text = "简介暂不可用，保存游戏信息时会重试。";
        }
        finally
        {
            if (_detailsRequest == request)
            {
                _detailsRequest = null;
                UpdateActions();
            }
        }
    }

    internal void RetranslateDescription()
    {
        if (SearchStep.SearchResults.SelectedItem is ScraperSearchRow row)
            ShowDescription(row, row.Metadata.Description, row.Metadata.Details);
    }

    private void ShowDescription(ScraperSearchRow row, string? description, ScrapedGameDetails? details)
    {
        string? text = ScrapedDetailsText.Format(description, details);
        SearchStep.PreviewPane.GameDescription.Text = text;
        _translationLoad = TranslateDescriptionAsync(row, description, details, text);
    }

    // 只在简介取到之后调用；翻译结果覆盖 preview 与 row.Metadata，保存时写入译文。
    private async Task TranslateDescriptionAsync(ScraperSearchRow row, string? description,
        ScrapedGameDetails? details, string? originalText)
    {
        CancelTranslation();
        if (SearchStep.TranslateDescriptionSwitch.IsChecked != true || _library is null
            || !DescriptionTranslator.NeedsTranslation(description))
            return;

        using var request = new CancellationTokenSource();
        _translationRequest = request;
        try
        {
            SearchStep.PreviewPane.GameDescription.Text = "正在翻译简介…";
            string title = row.Game.OriginalTitle ?? row.Game.Title;
            string? translated = await _library.TranslateDescriptionAsync(title, description!, request.Token);
            if (translated is null)
            {
                if (!request.IsCancellationRequested && ReferenceEquals(SearchStep.SearchResults.SelectedItem, row))
                    SearchStep.PreviewPane.GameDescription.Text = originalText;
                return;
            }

            if (request.IsCancellationRequested || !ReferenceEquals(SearchStep.SearchResults.SelectedItem, row))
                return;

            translated = DescriptionText.Clean(translated);
            if (translated is null)
                return;
            row.OverrideDescription(translated);
            SearchStep.PreviewPane.GameDescription.Text = ScrapedDetailsText.Format(translated, details);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_translationRequest, request))
                _translationRequest = null;
        }
    }

    private void CancelTranslation()
    {
        var request = _translationRequest;
        _translationRequest = null;
        request?.Cancel();
    }

    private void ClearDetails()
    {
        var request = _detailsRequest;
        _detailsRequest = null;
        request?.Cancel();
    }

    private void ShowArtwork(ScraperSearchRow? row)
    {
        _ = ShowCoverAsync(row);
        _ = ShowGalleryAsync(row);
    }

    private async Task ShowGalleryAsync(ScraperSearchRow? row)
    {
        ClearGallery();
        if (_closed || !SearchStep.IsVisible || row?.Game.VndbId is null || _library is null)
            return;

        var gallery = new CancellationTokenSource();
        _galleryRequest = gallery;
        var galleryToken = gallery.Token;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(galleryToken);
        SearchStep.PreviewPane.GallerySeparator.IsVisible = SearchStep.PreviewPane.Gallery.IsVisible = true;
        SearchStep.PreviewPane.Gallery.GalleryStatus.IsVisible = true;
        SearchStep.PreviewPane.Gallery.GalleryStatus.Text = "正在加载图片…";
        try
        {
            var result = await _library.GetVndbGalleryAsync(row.Game, request);
            if (_galleryRequest != gallery)
                return;

            SearchStep.PreviewPane.Gallery.GalleryImages.ItemsSource = result.Images.Select(image =>
                new VndbArtworkTile(image, _artworkPreviews.GetLoader(_library, row.Scraper, image.Thumbnail))).ToArray();
            SearchStep.PreviewPane.Gallery.GalleryImages.IsVisible = result.Images.Count > 0;
            SearchStep.PreviewPane.Gallery.ResetScroll();
            SearchStep.PreviewPane.Gallery.GalleryStatus.IsVisible = result.IsIncomplete || result.Images.Count == 0;
            SearchStep.PreviewPane.Gallery.GalleryStatus.Text = result.IsIncomplete
                ? result.Images.Count == 0 ? "图片暂不可用。" : "部分图片暂不可用。"
                : "VNDB 暂无截图或发行版图片。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_galleryRequest == gallery)
                SearchStep.PreviewPane.Gallery.GalleryStatus.Text = "图片加载已取消。";
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
                                          or JsonException or ArgumentException or InvalidOperationException)
        {
            if (_galleryRequest == gallery)
                SearchStep.PreviewPane.Gallery.GalleryStatus.Text = "图片暂不可用。";
        }
    }

    private void ClearGallery()
    {
        var request = _galleryRequest;
        // 先让旧请求失效，防止它在切换搜索结果后重新填充图集。
        _galleryRequest = null;
        request?.Cancel();
        request?.Dispose();
        SearchStep.PreviewPane.Gallery.GalleryImages.ItemsSource = null;
        SearchStep.PreviewPane.GallerySeparator.IsVisible = SearchStep.PreviewPane.Gallery.IsVisible = false;
        SearchStep.PreviewPane.Gallery.GalleryImages.IsVisible = false;
        SearchStep.PreviewPane.Gallery.GalleryStatus.IsVisible = false;
    }

    internal async void PreviewCover(object? sender, RoutedEventArgs e) =>
        await OpenImagePreviewAsync(sender as Button, selected: null);

    internal async void PreviewGalleryImage(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: VndbArtworkTile tile } button)
            await OpenImagePreviewAsync(button, tile);
    }

    private async Task OpenImagePreviewAsync(Button? button, VndbArtworkTile? selected)
    {
        if (_closed || _library is null || SearchStep.SearchResults.SelectedItem is not ScraperSearchRow row)
            return;

        var images = new List<VndbPreviewImage>();
        var metadata = row.Metadata;
        int index = -1;
        if (metadata.CoverThumbnail is not null || metadata.CoverOriginal is not null)
        {
            images.Add(new("游戏封面", metadata.CoverThumbnail, metadata.CoverOriginal));
            if (selected is null)
                index = 0;
        }
        if (metadata.Details is { } details && (details.AlternateCoverThumbnail ?? details.AlternateCoverOriginal) is not null)
            images.Add(new("Bangumi 封面", details.AlternateCoverThumbnail, details.AlternateCoverOriginal));

        foreach (var tile in SearchStep.PreviewPane.Gallery.GalleryImages.Items.OfType<VndbArtworkTile>())
        {
            if (ReferenceEquals(tile, selected))
                index = images.Count;
            images.Add(new(tile.Label, tile.Artwork.Thumbnail, tile.Artwork.Original));
        }
        if (index < 0)
            return;

        var preview = new VndbImagePreviewWindow(images, index,
            (address, token) => _artworkPreviews.GetBytesAsync(row.Scraper, new ScraperCoverSource(address, false), token),
            (address, token) => _artworkPreviews.GetBytesAsync(row.Scraper, new ScraperCoverSource(address, true), token))
        {
            Width = Math.Clamp(Bounds.Width - 64, 320, 1100),
            Height = Math.Clamp(Bounds.Height - 56, 250, 720),
            RequestedThemeVariant = ActualThemeVariant
        };
        await preview.ShowUntilClosedAsync(this);
        if (IsActive)
            button?.Focus();
    }

    private async Task ShowCoverAsync(ScraperSearchRow? row)
    {
        ClearCover();
        if (_closed || !SearchStep.IsVisible || row is null || _library is null)
            return;
        var metadata = row.Metadata;
        SearchStep.PreviewPane.CoverFrame.IsVisible = SearchStep.PreviewPane.CoverStatus.IsVisible = true;
        SearchStep.PreviewPane.CoverEnlargeButton.IsEnabled = ScraperCover.HasAddress(metadata);
        if (!SearchStep.PreviewPane.CoverEnlargeButton.IsEnabled)
        {
            SearchStep.PreviewPane.CoverStatus.Text = "来源暂无封面";
            return;
        }

        using var request = new CancellationTokenSource();
        _coverRequest = request;
        SearchStep.PreviewPane.CoverStatus.Text = "正在加载封面…";
        string? decodeError = null;
        try
        {
            using var activity = _library.BeginBackgroundActivity($"Downloading cover · {row.Scraper.Name} · {metadata.Title}",
                cancellation: request, priority: ActivityPriority.PreviewCover);
            var cover = await ScraperCover.LoadAsync(row.Scraper, metadata, 360, request.Token,
                failed: (address, stage, error) =>
                {
                    if (stage == "解码")
                        decodeError = error.Message;
                    LogCoverFailure(row, $"{stage}失败（{address.IdnHost}）。{Environment.NewLine}{error}");
                }, download: (image, token) => _artworkPreviews.GetBytesAsync(row.Scraper, image, token));
            if (_coverRequest != request || request.IsCancellationRequested)
            {
                cover?.Preview.Dispose();
                return;
            }

            _coverBytes = cover?.Bytes;
            SearchStep.PreviewPane.CoverPreview.Source = cover?.Preview;
            SearchStep.PreviewPane.CoverStatus.IsVisible = cover is null;
            if (cover is null)
            {
                SearchStep.PreviewPane.CoverStatus.Text = "封面暂不可用";
                if (decodeError is not null)
                    _library.Notify($"{row.Source} 封面解码失败。{decodeError}", priority: NotificationPriority.CoverDecodeFailed);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_coverRequest == request)
                SearchStep.PreviewPane.CoverStatus.Text = "封面加载已取消。";
        }
        catch (OperationCanceledException)
        {
            if (_coverRequest == request)
                SearchStep.PreviewPane.CoverStatus.Text = "封面暂不可用";
        }
        finally
        {
            if (_coverRequest == request)
                _coverRequest = null;
        }
    }

    [Conditional("DEBUG")]
    private static void LogCoverFailure(ScraperSearchRow row, string message) =>
        Trace.TraceError($"[cover preview] {row.Source} {message}");

    private void ClearCover()
    {
        var request = _coverRequest;
        _coverRequest = null;
        request?.Cancel();

        _coverBytes = null;
        var preview = SearchStep.PreviewPane.CoverPreview.Source as Bitmap;
        SearchStep.PreviewPane.CoverPreview.Source = null;
        preview?.Dispose();
        SearchStep.PreviewPane.CoverFrame.IsVisible = false;
    }

    private void UpdateActions()
    {
        bool ready = !_saving && _searchRequest is null;
        bool hasTitle = CurrentTitle.Length > 0;
        var selected = _resultsQuery == CurrentTitle ? SearchStep.SearchResults.SelectedItem as ScraperSearchRow : null;
        var metadata = selected?.Metadata;
        var names = metadata is null ? GameNames.Keys(CurrentTitle) : GameNames.Keys(metadata);
        var existing = _library?.LibraryGames.FirstOrDefault(card => card.Game.Id != _targetGameId
            && names.Overlaps(GameNames.Keys(card.Title, card.Game.OriginalTitle, card.Game.TranslatedTitle)));
        DuplicateNotice.IsVisible = existing is not null;
        DuplicateNotice.Text = existing is null ? null : $"「{existing.Title}」已在游戏库中。";
        SearchStep.SearchTitle.IsEnabled = ready;
        SearchStep.SearchSource.IsEnabled = !_saving && SearchStep.SearchSource.ItemCount > 0;
        ManualButton.IsEnabled = !IsUpdating && ready && hasTitle;
        SearchStep.SearchButton.IsEnabled = ready && hasTitle && CurrentSource is not null;
        bool needsVideo = NeedsOpeningVideoStep;
        AddButton.IsEnabled = ready && selected is not null && existing is null && (needsVideo || _detailsRequest is null);
        AddButton.Content = selected is not null && needsVideo ? "下一步" : IsUpdating ? "应用到此游戏" : "添加到游戏库";
        if (SearchStep.IsVisible)
            StepNumber.Text = needsVideo ? "2 / 3" : "2 / 2";
        SearchStep.SearchResults.IsEnabled = ready;
        BackButton.IsEnabled = CancelButton.IsEnabled = !_saving;
        UpdateOpeningVideoActions();
    }

    private async void AddSelected(object? sender, RoutedEventArgs e)
    {
        if (!AddButton.IsEnabled || SearchStep.SearchResults.SelectedItem is not ScraperSearchRow row)
            return;
        if (NeedsOpeningVideoStep)
        {
            _openingVideoRow = row;
            await EnterOpeningVideoStepAsync(row.Metadata);
        }
        else
            await SaveAsync(row.Title, row);
    }

    private async void AddManual(object? sender, RoutedEventArgs e)
    {
        if (!ManualButton.IsEnabled)
            return;
        if (NeedsOpeningVideoStep)
        {
            await EnterOpeningVideoStepAsync(new ScrapedGame("local", "", CurrentTitle));
            return;
        }

        await SaveAsync(CurrentTitle, null);
    }

    private async Task SaveAsync(string title, ScraperSearchRow? row, OpeningVideoChoice? openingVideo = null)
    {
        if (_library is null || _saving || _searchRequest is not null || title.Length == 0 || (IsUpdating && row is null))
            return;

        SaveError.IsVisible = false;
        _saving = true;
        UpdateActions();
        using var request = new CancellationTokenSource();
        try
        {
            if (row is not null && _detailsRequest is not null)
                await _detailsLoad;
            if (row is not null)
                await _translationLoad;
            SavedGameId = await _library.SaveSelectedGameAsync(title, row, _targetGameId, _executablePath, _coverBytes, request);
            if (_library.HomeOpeningVideoEnabled && openingVideo?.Video is { } picked)
                _ = _library.DownloadPickedOpeningVideoAsync(SavedGameId, picked, title);
            else if (_library.HomeOpeningVideoEnabled && openingVideo?.Steam is { } trailer)
                _ = _library.DownloadSteamOpeningVideoAsync(SavedGameId, trailer, openingVideo.Metadata.Title);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _library.Notify(error.Message, priority: NotificationPriority.AddGameFailed);
            ShowError(SaveError, error.Message);
        }
        finally
        {
            _saving = false;
            UpdateActions();
        }

        if (SavedGameId is not null)
            Close();
    }

    private static void ShowError(TextBlock control, string message)
    {
        control.Text = message;
        control.IsVisible = true;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    internal override bool PreventsClosing => _saving;
}
