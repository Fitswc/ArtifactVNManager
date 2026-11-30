using System;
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
using GalManager.Infrastructure.Metadata;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class AddGameWindow : Window
{
    private readonly Func<string, CancellationToken, Task<VndbSearchResult>>? _search;
    private readonly Func<GameDraft, VndbGame?, Task<string>>? _save;
    private readonly Func<Uri, CancellationToken, Task<byte[]>>? _downloadCover;
    private CancellationTokenSource? _searchRequest;
    private CancellationTokenSource? _coverRequest;
    private string? _executablePath;
    private string? _resultsQuery;
    private bool _enteredSearch;
    private bool _saving;
    private bool _closed;

    public AddGameWindow()
    {
        InitializeComponent();
        BrowseBundleButton.IsVisible = OperatingSystem.IsMacOS();
        Opened += (_, _) => GamePath.Focus();
        Closed += (_, _) =>
        {
            _closed = true;
            CancelSearch();
            ClearCover();
        };
    }

    internal AddGameWindow(Func<string, CancellationToken, Task<VndbSearchResult>> search,
        Func<GameDraft, VndbGame?, Task<string>> save, Func<Uri, CancellationToken, Task<byte[]>> downloadCover) : this()
    {
        _search = search;
        _save = save;
        _downloadCover = downloadCover;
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
        if (SearchResults.SelectedItem is VndbSearchRow row)
            _ = ShowCoverAsync(row.Game.CoverThumbnail);
        SearchTitle.Focus();
        UpdateActions();
        if (_resultsQuery != CurrentTitle)
            await SearchAsync();
    }

    private void Back(object? sender, RoutedEventArgs e)
    {
        CancelSearch();
        ClearCover();
        ShowStep(search: false);
        (NotLocal.IsChecked == true ? (Control)NotLocal : GamePath).Focus();
    }

    private void ShowStep(bool search)
    {
        PathStep.IsVisible = NextButton.IsVisible = NextButton.IsDefault = !search;
        SearchStep.IsVisible = BackButton.IsVisible = ManualButton.IsVisible = AddButton.IsVisible = search;
        StepHeading.Text = search ? "在 VNDB 中匹配游戏" : "选择游戏路径";
        StepNumber.Text = search ? "2 / 2" : "1 / 2";
        SaveError.IsVisible = false;
        if (WindowState != WindowState.Normal)
            WindowState = WindowState.Normal;
        CanResize = search;

        double width = search ? 1000 : 580;
        double height = search ? 640 : 286;
        var screen = Screens.ScreenFromWindow(this);
        if (screen is not null)
        {
            var area = screen.WorkingArea;
            double scale = RenderScaling;
            width = Math.Min(width, area.Width / scale - 32);
            height = Math.Min(height, area.Height / scale - 44);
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

    private void ChangeSearchTitle(object? sender, TextChangedEventArgs e)
    {
        if (_searchRequest is null && _resultsQuery != CurrentTitle)
        {
            ClearResults();
            SearchStatus.Text = "输入标题后搜索 VNDB。";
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
        if (_closed || _saving || _search is null || _searchRequest is not null || title.Length == 0)
            return;

        using var request = new CancellationTokenSource();
        _searchRequest = request;
        ClearResults();
        SearchStatus.Text = "正在搜索 VNDB…";
        UpdateActions();
        try
        {
            var result = await _search(title, request.Token);
            if (_searchRequest != request || _closed)
                return;

            _resultsQuery = title;
            SearchResults.ItemsSource = result.Games.Select(game => new VndbSearchRow(game)).ToArray();
            SearchStatus.Text = result.Games.Count == 0
                ? "未找到匹配游戏。试试其他标题，或手动添加。"
                : result.More ? $"显示前 {result.Games.Count} 条结果，可用更完整的标题缩小范围。"
                : $"找到 {result.Games.Count} 条结果";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested || _closed)
        {
        }
        catch (OperationCanceledException)
        {
            if (_searchRequest == request)
                SearchStatus.Text = "VNDB 查询超时，请重试。";
        }
        catch (HttpRequestException error)
        {
            if (_searchRequest == request)
                SearchStatus.Text = error.StatusCode == HttpStatusCode.TooManyRequests
                    ? error.Message : "无法连接 VNDB，请重试或手动添加。";
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            if (_searchRequest == request)
                SearchStatus.Text = "无法读取 VNDB 的返回结果，请重试。";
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
            SearchStatus.Text = "输入标题后搜索 VNDB。";
        UpdateActions();
    }

    private void SelectResult(object? sender, SelectionChangedEventArgs e)
    {
        var row = SearchResults.SelectedItem as VndbSearchRow;
        Details.Content = row;
        DetailsHint.IsVisible = row is null;
        DetailsScroll.Offset = default;
        SaveError.IsVisible = false;
        UpdateActions();
        _ = ShowCoverAsync(row?.Game.CoverThumbnail);
    }

    private async Task ShowCoverAsync(Uri? thumbnail)
    {
        ClearCover();
        if (_closed || !SearchStep.IsVisible || thumbnail is null || _downloadCover is null)
            return;

        using var request = new CancellationTokenSource();
        _coverRequest = request;
        CoverFrame.IsVisible = CoverStatus.IsVisible = true;
        CoverStatus.Text = "正在加载封面…";
        try
        {
            byte[] bytes = await _downloadCover(thumbnail, request.Token);
            var preview = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return new Bitmap(stream);
            }, request.Token);

            if (_coverRequest == request)
            {
                CoverPreview.Source = preview;
                CoverStatus.IsVisible = false;
            }
            else
            {
                preview.Dispose();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
            or ArgumentException or InvalidOperationException or NotSupportedException)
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

    private void ClearCover()
    {
        var request = _coverRequest;
        _coverRequest = null;
        request?.Cancel();

        var preview = CoverPreview.Source as Bitmap;
        CoverPreview.Source = null;
        preview?.Dispose();
        CoverFrame.IsVisible = false;
    }

    private void UpdateActions()
    {
        bool ready = !_saving && _searchRequest is null;
        SearchTitle.IsEnabled = ready;
        SearchButton.IsEnabled = ManualButton.IsEnabled = ready && CurrentTitle.Length > 0;
        AddButton.IsEnabled = ready && _resultsQuery == CurrentTitle && SearchResults.SelectedItem is VndbSearchRow;
        SearchResults.IsEnabled = ready;
        BackButton.IsEnabled = CancelButton.IsEnabled = !_saving;
    }

    private async void AddSelected(object? sender, RoutedEventArgs e)
    {
        if (_resultsQuery == CurrentTitle && SearchResults.SelectedItem is VndbSearchRow row)
            await SaveAsync(row.Title, row.Game);
    }

    private async void AddManual(object? sender, RoutedEventArgs e) => await SaveAsync(CurrentTitle, null);

    private async Task SaveAsync(string title, VndbGame? metadata)
    {
        if (_save is null || _saving || _searchRequest is not null || title.Length == 0)
            return;

        SaveError.IsVisible = false;
        _saving = true;
        UpdateActions();
        string? id = null;
        try
        {
            var draft = new GameDraft(title, metadata?.OriginalTitle, metadata?.ChineseTitle,
                metadata?.Developer, metadata?.ReleaseDate, metadata?.Rating,
                InstallDirectory: _executablePath is null ? null : Path.GetDirectoryName(_executablePath),
                ExecutablePath: _executablePath);
            id = await _save(draft, metadata);
        }
        catch (Exception error)
        {
            ShowError(SaveError, error.Message);
        }
        finally
        {
            _saving = false;
            UpdateActions();
        }

        if (id is not null)
            Close(id);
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
