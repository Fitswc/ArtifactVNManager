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
using GalManager.Core.Library;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class AddGameWindow : Window
{
    private readonly MainViewModel? _library;
    private readonly string? _targetGameId;
    private readonly bool _targetHasLocalGame;
    private readonly bool _targetHasOpeningVideo;
    private bool IsUpdating => _targetGameId is not null;
    internal string? SavedGameId { get; private set; }
    private byte[]? _coverBytes;
    private CancellationTokenSource? _searchRequest;
    private CancellationTokenSource? _detailsRequest;
    private CancellationTokenSource? _coverRequest;
    private CancellationTokenSource? _galleryRequest;
    private string? _executablePath;
    private string? _resultsQuery;
    private bool _enteredSearch;
    private bool _saving;
    private bool _closed;

    public AddGameWindow()
    {
        InitializeComponent();
        BrowseBundleButton.IsVisible = OperatingSystem.IsMacOS();
        Opened += async (_, _) =>
        {
            if (IsUpdating)
            {
                SearchTitle.Focus();
                await SearchAsync();
            }
            else
            {
                GamePath.Focus();
            }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            if (_library is not null)
                _library.PropertyChanged -= OnLibraryPropertyChanged;
            CancelSearch();
            ClearDetails();
            ClearCover();
            ClearGallery();
            _openingVideoSearch?.Cancel();
        };
    }

    internal AddGameWindow(MainViewModel library, IReadOnlyList<IMetadataScraper> sources, string? sourceWarning,
        GameCard? target = null) : this()
    {
        _library = library;
        _targetGameId = target?.Game.Id;
        _targetHasLocalGame = target?.Game is { InstallDirectory: not null } or { ExecutablePath: not null };
        _targetHasOpeningVideo = _targetGameId is not null && library.HasOpeningVideo(_targetGameId);
        SourceWarning.Text = sourceWarning;
        SourceWarning.IsVisible = sourceWarning is not null;
        SearchSource.ItemsSource = sources;
        SearchSource.SelectedItem = sources.FirstOrDefault(source => source.Id == target?.Game.ExternalSource)
            ?? (sources.Count > 0 ? sources[0] : null);
        if (target is not null)
        {
            Title = "搜索游戏信息";
            StepNumber.IsVisible = false;
            CancelButton.Content = "关闭";
            AddButton.Content = "应用到此游戏";
            SearchTitle.Text = target.Title;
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
    }

    private async void Browse(object? sender, RoutedEventArgs e) => await PickPathAsync(async () =>
    {
        var types = new FilePickerFileType("游戏启动文件")
        {
            Patterns = OperatingSystem.IsWindows() ? ["*.exe"] : ["*.sh", "*.app"]
        };
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择游戏启动文件",
            FileTypeFilter = OperatingSystem.IsWindows() ? [types] : [types, FilePickerFileTypes.All]
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath() ?? throw new ArgumentException("请选择本地文件。");
    });

    private async void BrowseBundle(object? sender, RoutedEventArgs e) => await PickPathAsync(async () =>
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择 .app 应用" });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath() ?? throw new ArgumentException("请选择本地目录。");
    });

    private async Task PickPathAsync(Func<Task<string?>> pick)
    {
        try
        {
            if (await pick() is { } path && !_closed)
            {
                LocalGameExecutable.Validate(path);
                GamePath.Text = path;
                PathError.IsVisible = false;
                NextButton.Focus();
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or NotSupportedException)
        {
            ShowError(PathError, error.Message);
        }
    }

    private void ChangeLocalMode(object? sender, RoutedEventArgs e) => PathError.IsVisible = false;

    private async void Next(object? sender, RoutedEventArgs e)
    {
        string? path = NotLocal.IsChecked == true ? null : GamePath.Text?.Trim().Trim('"');
        try
        {
            if (NotLocal.IsChecked != true)
                LocalGameExecutable.Validate(path);
        }
        catch (ArgumentException error)
        {
            ShowError(PathError, error.Message);
            GamePath.Focus();
            return;
        }

        PathError.IsVisible = false;
        if (!_enteredSearch || !string.Equals(path, _executablePath, StringComparison.Ordinal))
        {
            _executablePath = path;
            _enteredSearch = true;
            ClearResults();
            SearchTitle.Text = path is null ? "" : Path.GetFileNameWithoutExtension(path);
        }

        ShowStep(search: true);
        if (SearchResults.SelectedItem is ScraperSearchRow row)
            ShowArtwork(row);
        SearchTitle.Focus();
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
        (NotLocal.IsChecked == true ? (Control)NotLocal : GamePath).Focus();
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

    private string CurrentTitle => SearchTitle.Text?.Trim() ?? "";
    private IMetadataScraper? CurrentSource => SearchSource.SelectedItem as IMetadataScraper;

    private void ChangeSearchSource(object? sender, SelectionChangedEventArgs e)
    {
        CancelSearch();
        ClearResults();
        SetSearchPrompt();
        UpdateActions();
    }

    private string ManualAddSuffix => IsUpdating ? "。" : "，或手动添加。";

    private void SetSearchPrompt() => SearchStatus.Text = CurrentSource is { } source
        ? $"输入标题后搜索 {source.Name}。"
        : IsUpdating ? "当前没有启用的刮削源。" : "当前没有启用的刮削源，可以手动添加游戏。";

    private void ChangeSearchTitle(object? sender, TextChangedEventArgs e)
    {
        if (_searchRequest is null && _resultsQuery != CurrentTitle)
        {
            ClearResults();
            SetSearchPrompt();
        }
        UpdateActions();
    }

    private async void SearchOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await SearchAsync();
    }

    private async void Search(object? sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        string title = CurrentTitle;
        if (_closed || _saving || _library is null || CurrentSource is not { } scraper
            || _searchRequest is not null || title.Length == 0)
            return;

        using var request = new CancellationTokenSource();
        _searchRequest = request;
        ClearResults();
        SearchStatus.Text = $"正在搜索 {scraper.Name}…";
        UpdateActions();
        try
        {
            var result = await _library.SearchMetadataAsync(scraper, title, request);
            if (_searchRequest != request || _closed)
                return;

            _resultsQuery = title;
            SearchResults.ItemsSource = result.Games.Select(game => new ScraperSearchRow(scraper, game)).ToArray();
            SearchStatus.Text = result.Games.Count == 0
                ? "未找到匹配游戏。试试其他标题" + ManualAddSuffix
                : result.More ? $"显示前 {result.Games.Count} 条结果，可用更完整的标题缩小范围。"
                    : $"找到 {result.Games.Count} 条结果";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested || _closed)
        {
            if (_searchRequest == request)
                SearchStatus.Text = "搜索已取消。";
        }
        catch (OperationCanceledException)
        {
            if (_searchRequest == request)
                SearchStatus.Text = $"{scraper.Name} 查询超时，请重试。";
        }
        catch (HttpRequestException error)
        {
            if (_searchRequest == request)
                SearchStatus.Text = error.StatusCode == HttpStatusCode.TooManyRequests
                    ? $"{scraper.Name} 查询过于频繁，请稍后重试。"
                    : $"无法连接 {scraper.Name}，请重试{ManualAddSuffix}";
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException)
        {
            if (_searchRequest == request)
                SearchStatus.Text = $"无法读取 {scraper.Name} 的返回结果，请重试。";
        }
        finally
        {
            if (_searchRequest == request)
            {
                _searchRequest = null;
                UpdateActions();
                if (SearchStep.IsVisible)
                    SearchTitle.Focus();
            }
        }
    }

    private void ClearResults()
    {
        _resultsQuery = null;
        SearchResults.SelectedItem = null;
        SearchResults.ItemsSource = null;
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

    private void SelectResult(object? sender, SelectionChangedEventArgs e)
    {
        var row = SearchResults.SelectedItem as ScraperSearchRow;
        Details.Content = row;
        DetailsHint.IsVisible = row is null;
        DetailsScroll.IsVisible = row is not null;
        DetailsScroll.Offset = default;
        SaveError.IsVisible = false;
        ClearDetails();
        ShowArtwork(row);
        _ = ShowDetailsAsync(row);
    }

    private async Task ShowDetailsAsync(ScraperSearchRow? row)
    {
        GameDescription.Text = row is null ? null : ScrapedDetailsText.Format(row.Metadata.Description, row.Metadata.Details);
        if (_closed || _library is null || row?.Scraper is not IMetadataScraperWithDetails || row.LoadedDetails is not null)
        {
            UpdateActions();
            return;
        }

        using var request = new CancellationTokenSource();
        _detailsRequest = request;
        GameDescription.Text = "正在读取简介…";
        UpdateActions();
        try
        {
            var metadata = await _library.ReadScraperDetailsAsync(row, request);
            if (_detailsRequest == request)
            {
                GameDescription.Text = ScrapedDetailsText.Format(metadata.Description ?? row.Game.Description, metadata.Details);
                if (row.ApplyDetails(metadata))
                    _ = ShowCoverAsync(row);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException
                                          or IOException or InvalidDataException or JsonException)
        {
            if (_detailsRequest == request)
                GameDescription.Text = "简介暂不可用，保存游戏信息时会重试。";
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

    private void ClearDetails()
    {
        var request = _detailsRequest;
        _detailsRequest = null;
        request?.Cancel();
    }

    private void ArrangeDetailHeader(object? sender, SizeChangedEventArgs e)
    {
        bool stack = e.NewSize.Width < 370;
        Grid.SetColumn(Details, stack ? 0 : 1);
        Grid.SetColumnSpan(Details, stack ? 2 : 1);
        Grid.SetRow(Details, stack ? 1 : 0);
        CoverFrame.Margin = stack ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 16, 0);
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

        using var request = new CancellationTokenSource();
        _galleryRequest = request;
        GallerySeparator.IsVisible = GalleryPanel.IsVisible = true;
        GalleryStatus.IsVisible = true;
        GalleryStatus.Text = "正在加载图片…";
        try
        {
            var result = await _library.GetVndbGalleryAsync(row.Game, request);
            if (_galleryRequest != request)
                return;

            GalleryImages.ItemsSource = result.Images.Select(image => new VndbArtworkTile(image,
                (address, token) => _library.DownloadScraperImageAsync(row.Scraper, address, original: false, token))).ToArray();
            GalleryScroll.IsVisible = result.Images.Count > 0;
            GalleryStatus.IsVisible = result.IsIncomplete || result.Images.Count == 0;
            GalleryStatus.Text = result.IsIncomplete
                ? result.Images.Count == 0 ? "图片暂不可用。" : "部分图片暂不可用。"
                : "VNDB 暂无截图或发行版图片。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_galleryRequest == request)
                GalleryStatus.Text = "图片加载已取消。";
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
                                          or JsonException or ArgumentException or InvalidOperationException)
        {
            if (_galleryRequest == request)
                GalleryStatus.Text = "图片暂不可用。";
        }
        finally
        {
            if (_galleryRequest == request)
                _galleryRequest = null;
        }
    }

    private void ClearGallery()
    {
        var request = _galleryRequest;
        _galleryRequest = null;
        request?.Cancel();
        GalleryImages.ItemsSource = null;
        GallerySeparator.IsVisible = GalleryPanel.IsVisible = false;
        GalleryScroll.IsVisible = false;
        GalleryScroll.Offset = default;
        GalleryStatus.IsVisible = false;
    }

    private async void PreviewCover(object? sender, RoutedEventArgs e) =>
        await OpenImagePreviewAsync(sender as Button, selected: null);

    private async void PreviewGalleryImage(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: VndbArtworkTile tile } button)
            await OpenImagePreviewAsync(button, tile);
    }

    private async Task OpenImagePreviewAsync(Button? button, VndbArtworkTile? selected)
    {
        if (_closed || _library is null || SearchResults.SelectedItem is not ScraperSearchRow row)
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

        foreach (var tile in GalleryImages.Items.OfType<VndbArtworkTile>())
        {
            if (ReferenceEquals(tile, selected))
                index = images.Count;
            images.Add(new(tile.Label, tile.Artwork.Thumbnail, tile.Artwork.Original));
        }
        if (index < 0)
            return;

        var preview = new VndbImagePreviewWindow(images, index,
            (address, token) => _library.DownloadScraperImageAsync(row.Scraper, address, original: false, token),
            (address, token) => _library.DownloadScraperImageAsync(row.Scraper, address, original: true, token))
        {
            Width = Math.Clamp(Bounds.Width - 64, 320, 1100),
            Height = Math.Clamp(Bounds.Height - 56, 250, 720),
            RequestedThemeVariant = ActualThemeVariant
        };
        await preview.ShowOwnedAsync(this);
        if (IsActive)
            button?.Focus();
    }

    private async Task ShowCoverAsync(ScraperSearchRow? row)
    {
        ClearCover();
        if (_closed || !SearchStep.IsVisible || row is null || _library is null)
            return;
        var metadata = row.Metadata;
        CoverFrame.IsVisible = CoverStatus.IsVisible = true;
        CoverEnlargeButton.IsEnabled = (metadata.CoverThumbnail ?? metadata.CoverOriginal) is not null;
        if (!CoverEnlargeButton.IsEnabled)
        {
            CoverStatus.Text = "来源暂无封面";
            return;
        }

        using var request = new CancellationTokenSource();
        _coverRequest = request;
        CoverStatus.Text = "正在加载封面…";
        string? decodeError = null;
        try
        {
            var cover = await _library.LoadScraperCoverAsync(row.Scraper, metadata, 360, request,
                failed: (address, stage, error) =>
                {
                    if (stage == "解码")
                        decodeError = error.Message;
                    LogCoverFailure(row, $"{stage}失败（{address.IdnHost}）。{Environment.NewLine}{error}");
                });
            if (_coverRequest != request || request.IsCancellationRequested)
            {
                cover?.Preview.Dispose();
                return;
            }

            _coverBytes = cover?.Bytes;
            CoverPreview.Source = cover?.Preview;
            CoverStatus.IsVisible = cover is null;
            if (cover is null)
            {
                CoverStatus.Text = "封面暂不可用";
                if (decodeError is not null)
                    _library.Notify($"{row.Source} 封面解码失败。{decodeError}");
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_coverRequest == request)
                CoverStatus.Text = "封面加载已取消。";
        }
        catch (OperationCanceledException)
        {
            if (_coverRequest == request)
                CoverStatus.Text = "封面暂不可用";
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
        var preview = CoverPreview.Source as Bitmap;
        CoverPreview.Source = null;
        preview?.Dispose();
        CoverFrame.IsVisible = false;
    }

    private void UpdateActions()
    {
        bool ready = !_saving && _searchRequest is null;
        bool hasTitle = CurrentTitle.Length > 0;
        var selected = _resultsQuery == CurrentTitle ? SearchResults.SelectedItem as ScraperSearchRow : null;
        var metadata = selected?.Metadata;
        var names = metadata is null ? GameNames.Keys(CurrentTitle) : GameNames.Keys(metadata);
        var existing = _library?.LibraryGames.FirstOrDefault(card => card.Game.Id != _targetGameId
            && names.Overlaps(GameNames.Keys(card.Title, card.Game.OriginalTitle, card.Game.TranslatedTitle)));
        DuplicateNotice.IsVisible = existing is not null;
        DuplicateNotice.Text = existing is null ? null : $"「{existing.Title}」已在游戏库中。";
        SearchTitle.IsEnabled = ready;
        SearchSource.IsEnabled = !_saving && SearchSource.ItemCount > 0;
        ManualButton.IsEnabled = !IsUpdating && ready && hasTitle;
        SearchButton.IsEnabled = ready && hasTitle && CurrentSource is not null;
        AddButton.IsEnabled = ready && _detailsRequest is null && selected is not null && existing is null;
        bool needsVideo = selected is not null && NeedsOpeningVideoStep(selected);
        AddButton.Content = needsVideo ? "下一步：片头视频" : IsUpdating ? "应用到此游戏" : "添加到游戏库";
        if (SearchStep.IsVisible)
            StepNumber.Text = needsVideo ? "2 / 3" : "2 / 2";
        SearchResults.IsEnabled = ready;
        BackButton.IsEnabled = CancelButton.IsEnabled = !_saving;
        UpdateOpeningVideoActions();
    }

    private async void AddSelected(object? sender, RoutedEventArgs e)
    {
        if (!AddButton.IsEnabled || SearchResults.SelectedItem is not ScraperSearchRow row)
            return;
        if (NeedsOpeningVideoStep(row))
            await EnterOpeningVideoStepAsync(row);
        else
            await SaveAsync(row.Title, row);
    }

    private async void AddManual(object? sender, RoutedEventArgs e) => await SaveAsync(CurrentTitle, null);

    private async Task SaveAsync(string title, ScraperSearchRow? row)
    {
        if (_library is null || _saving || _searchRequest is not null || title.Length == 0 || (IsUpdating && row is null))
            return;

        SaveError.IsVisible = false;
        _saving = true;
        UpdateActions();
        using var request = new CancellationTokenSource();
        try
        {
            SavedGameId = await _library.SaveSelectedGameAsync(title, row, _targetGameId, _executablePath, _coverBytes, request);
            var previewed = row?.Metadata;
            var metadata = row is null ? null : row.LoadedDetails ?? await _library.ReadScraperDetailsAsync(row, request);

            // Kick the trailer off now so it downloads alongside the cover art instead of after it.
            Task<MainViewModel.PendingOpeningVideo?>? opening = metadata is null
                ? null
                : _library.PrepareOpeningVideoAsync(metadata.Title, metadata.VndbId, metadata.Details?.SteamAppId);
            byte[]? cover = null;
            if (row is not null && metadata is not null)
            {
                if (metadata.CoverThumbnail == previewed?.CoverThumbnail && metadata.CoverOriginal == previewed?.CoverOriginal)
                    cover = _coverBytes;
                cover ??= await _library.ReadCoverForImportAsync(row.Scraper, metadata, request);
            }
            request.Token.ThrowIfCancellationRequested();
            bool coverUnavailable = cover is null && (metadata?.CoverThumbnail ?? metadata?.CoverOriginal) is not null;
            if (_targetGameId is { } target && metadata is not null)
            {
                await _library.ApplyScrapedMetadataAsync(target, metadata, cover);
                SavedGameId = target;
                _library.Notify(coverUnavailable ? "游戏信息已更新，封面暂不可用。" : "游戏信息已更新。",
                    coverUnavailable ? NotificationSeverity.Warning : NotificationSeverity.Information);
            }
            else
            {
                var draft = GameDraft.ForImport(title, metadata,
                    _executablePath is null ? null : Path.GetDirectoryName(_executablePath), _executablePath);
                SavedGameId = await _library.AddGameAsync(draft, metadata, cover);
                if (coverUnavailable)
                    _library.LibraryNotice = "游戏已添加，封面暂不可用。";
            }

            if (opening is not null && SavedGameId is { Length: > 0 } savedGameId)
                _ = CommitOpeningAsync(savedGameId, opening);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _library.Notify(error.Message);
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

    // Save must not wait for a multi-hundred-megabyte download, so the rename happens in the
    // background once the pending file is ready.
    private async Task CommitOpeningAsync(string gameId, Task<MainViewModel.PendingOpeningVideo?> opening)
    {
        try
        {
            _library?.CommitOpeningVideo(gameId, await opening);
        }
        catch (Exception error)
        {
            Trace.TraceWarning($"Opening video download failed for {gameId}: {error.Message}");
        }
    }

    private static void ShowError(TextBlock control, string message)
    {
        control.Text = message;
        control.IsVisible = true;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_saving)
            e.Cancel = true;
        base.OnClosing(e);
    }
}
