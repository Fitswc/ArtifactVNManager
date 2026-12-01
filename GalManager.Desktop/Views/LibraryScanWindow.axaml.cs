using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GalManager.Core.Library;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class LibraryScanWindow : Window
{
    private readonly MainViewModel? _library;
    private readonly CancellationTokenSource _scanLifetime = new();
    private GameScanRow[] _rows = [];
    private bool _scanning;
    private bool _importing;
    private bool _closed;

    public LibraryScanWindow() => InitializeComponent();

    internal LibraryScanWindow(MainViewModel library) : this() => _library = library;

    private async void Browse(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择扫描目录" });
            if (!_closed && folders.Count != 0)
                FolderPath.Text = folders[0].TryGetLocalPath() ?? throw new ArgumentException("请选择本地目录。");
        }
        catch (Exception error)
        {
            if (!_closed)
                ShowError(error.Message);
        }
    }

    private void ChangeFolder(object? sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _scanning || _importing)
            return;

        _rows = [];
        Results.ItemsSource = _rows;
        Summary.Text = "选择目录后扫描，再勾选要入库的游戏。";
        Failure.IsVisible = false;
        UpdateButtons();
    }

    private async void Scan(object? sender, RoutedEventArgs e)
    {
        if (_library is null || _scanning || _importing || string.IsNullOrWhiteSpace(FolderPath.Text))
            return;

        _scanning = true;
        Failure.IsVisible = false;
        _rows = [];
        Results.ItemsSource = _rows;
        Summary.Text = "正在扫描目录…";
        UpdateButtons();
        var token = _scanLifetime.Token;
        try
        {
            var scan = await _library.ScanGamesAsync(FolderPath.Text.Trim(), token);
            if (_closed)
                return;

            _rows = scan.Candidates.Select(candidate => new GameScanRow(candidate)).ToArray();
            Results.ItemsSource = _rows;
            int duplicates = _rows.Count(row => !row.CanImport);
            Summary.Text = _rows.Length == 0 ? "未找到可添加的启动文件。" : $"找到 {_rows.Length} 项，{duplicates} 项已入库。";
            if (scan.UnreadableDirectories > 0)
                Summary.Text += $"有 {scan.UnreadableDirectories} 个目录无法读取。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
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

    private async void Import(object? sender, RoutedEventArgs e)
    {
        if (_library is null || _scanning || _importing)
            return;

        var selected = _rows.Where(row => row.CanImport && row.IsSelected).Select(row => row.Candidate).ToArray();
        if (selected.Length == 0)
            return;

        _importing = true;
        Failure.IsVisible = false;
        UpdateButtons();
        IReadOnlyList<string> ids;
        try
        {
            ids = await _library.ImportScannedGamesAsync(selected);
        }
        catch (Exception error)
        {
            ShowError(error.Message);
            return;
        }
        finally
        {
            _importing = false;
            UpdateButtons();
        }
        Close(new GameScanImportResult(ids, selected.Length));
    }

    private void UpdateSelection(object? sender, RoutedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        bool busy = _scanning || _importing;
        int count = _rows.Count(row => row.CanImport && row.IsSelected);
        FolderPath.IsEnabled = BrowseButton.IsEnabled = !busy;
        ScanButton.IsEnabled = !busy && !string.IsNullOrWhiteSpace(FolderPath.Text);
        Results.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy && count > 0;
        CancelButton.IsEnabled = !_importing;
        SelectionCount.Text = _importing ? "正在入库…" : $"已选 {count} 款";
    }

    private void ShowError(string message)
    {
        Failure.Text = message;
        Failure.IsVisible = true;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_importing)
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

internal sealed record GameScanImportResult(IReadOnlyList<string> Ids, int Requested);
