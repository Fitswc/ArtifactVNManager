using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class LibraryScanWindow : Window
{
    private const string InitialSummary = "通过“浏览”选择文件夹后会自动扫描。";
    private readonly MainViewModel? _library;
    private readonly CancellationTokenSource _scanLifetime = new();
    private GameScanRow[] _rows = [];
    private string? _requestedDirectory;
    private bool _scanning;
    private bool _matching;
    private bool _closed;
    internal GameScanImportResult? ImportResult { get; private set; }

    public LibraryScanWindow() => InitializeComponent();

    internal LibraryScanWindow(MainViewModel library) : this() => _library = library;

    private string ScanDirectory => FolderPath.Text?.Trim() ?? "";

    private async void Browse(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择扫描目录" });
            if (!_closed && folders.Count != 0)
            {
                FolderPath.Text = folders[0].TryGetLocalPath() ?? throw new ArgumentException("请选择本地目录。");
                await ScanAsync();
            }
        }
        catch (Exception error)
        {
            if (!_closed)
                ShowError(error.Message);
        }
    }

    private void ChangeFolder(object? sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _scanning || _matching || LocalGameScanner.PathComparer.Equals(ScanDirectory, _requestedDirectory))
            return;

        // 修改扫描目录后清除旧结果，避免用户继续导入上一次扫描的启动项。
        _requestedDirectory = null;
        _rows = [];
        Results.ItemsSource = _rows;
        Summary.Text = ScanDirectory.Length == 0 ? InitialSummary : "点击“再次扫描”以扫描输入的目录。";
        Failure.IsVisible = false;
        UpdateButtons();
    }

    private async void Scan(object? sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        string directory = ScanDirectory;
        if (_closed || _library is null || _scanning || _matching || directory.Length == 0)
            return;

        _scanning = true;
        _requestedDirectory = directory;
        Failure.IsVisible = false;
        _rows = [];
        Results.ItemsSource = _rows;
        Summary.Text = "正在扫描目录…";
        UpdateButtons();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_scanLifetime.Token);
        try
        {
            var scan = await _library.ScanGamesAsync(directory, request);
            if (_closed)
                return;

            _rows = scan.Candidates.Select(candidate => new GameScanRow(candidate)).ToArray();
            var folders = _rows.GroupBy(row => row.Candidate.InstallDirectory, LocalGameScanner.PathComparer).ToArray();
            Results.ItemsSource = folders.SelectMany(folder => folder.Cast<object>().Prepend(new GameScanFolder(folder.Key))).ToArray();
            int duplicates = _rows.Count(row => !row.CanImport);
            Summary.Text = _rows.Length == 0 ? "未找到可添加的启动文件。"
                : $"找到 {folders.Length} 个文件夹、{_rows.Length} 个启动文件，{duplicates} 项已入库。";
            if (scan.UnreadableDirectories > 0)
                Summary.Text += $"有 {scan.UnreadableDirectories} 个目录无法读取。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!_closed)
                Summary.Text = "扫描已取消。";
        }
        catch (Exception error)
        {
            if (!_closed)
            {
                Summary.Text = "扫描未完成。";
                ShowError(error.Message);
            }
        }
        finally
        {
            _scanning = false;
            if (!_closed)
                UpdateButtons();
        }
    }

    private async void OpenMatching(object? sender, RoutedEventArgs e)
    {
        if (_library is null || _scanning || _matching)
            return;

        var selected = _rows.Where(row => row.CanImport && row.IsSelected).Select(row => row.Candidate).ToArray();
        if (selected.Length == 0)
            return;

        _matching = true;
        Failure.IsVisible = false;
        UpdateButtons();
        try
        {
            var (sources, warning) = await _library.ReadScraperSourcesAsync();
            var dialog = new BatchMetadataWindow(_library, selected, sources, warning)
            {
                RequestedThemeVariant = ActualThemeVariant
            };
            await dialog.ShowNextStepAsync(this, () => dialog.ImportResult is null);
            ImportResult = dialog.ImportResult;
        }
        catch (Exception error)
        {
            ShowError(error.Message);
            return;
        }
        finally
        {
            _matching = false;
            UpdateButtons();
        }
        if (ImportResult is not null)
            Close();
    }

    private void UpdateSelection(object? sender, RoutedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        bool busy = _scanning || _matching;
        int count = _rows.Count(row => row.CanImport && row.IsSelected);
        FolderPath.IsEnabled = BrowseButton.IsEnabled = !busy;
        ScanButton.IsEnabled = !busy && ScanDirectory.Length > 0;
        Results.IsEnabled = !busy;
        NextButton.IsEnabled = !busy && count > 0;
        CancelButton.IsEnabled = !_matching;
        SelectionCount.Text = $"已选 {count} 个启动文件";
    }

    private void ShowError(string message)
    {
        Failure.Text = message;
        Failure.IsVisible = true;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_matching)
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _scanLifetime.Cancel();
        _scanLifetime.Dispose();
        base.OnClosed(e);
    }
}

internal sealed record GameScanImportResult(IReadOnlyList<string> Ids, int Requested, bool HasUncachedCovers = false);
