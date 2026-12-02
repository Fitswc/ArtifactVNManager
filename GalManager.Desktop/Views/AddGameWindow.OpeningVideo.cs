using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GalManager.Infrastructure.Metadata;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class AddGameWindow
{
    private ScraperSearchRow? _openingVideoRow;
    private CancellationTokenSource? _openingVideoSearch;
    private bool? _hasSteamRelease;
    private string? _blockedBilibiliQuery;

    private bool NeedsOpeningVideoStep(ScraperSearchRow row) => row.Metadata.VndbId is not null && !_targetHasOpeningVideo;

    private async Task EnterOpeningVideoStepAsync(ScraperSearchRow row)
    {
        _openingVideoRow = row;
        OpeningVideoQuery.Text = $"{row.Metadata.OriginalTitle ?? row.Metadata.Title} OP";
        SearchStep.IsVisible = ManualButton.IsVisible = AddButton.IsVisible = false;
        OpeningVideoStep.IsVisible = BackButton.IsVisible = true;
        StepHeading.Text = "选择片头视频";
        StepNumber.Text = "3 / 3";
        PackedOpeningVideo.IsVisible = _executablePath is not null || _targetHasLocalGame;
        PackedOpeningVideo.IsChecked = false;
        SaveError.IsVisible = false;
        var search = SearchOpeningVideosAsync();
        SkipOpeningVideoButton.Focus();
        await search;
    }

    private void LeaveOpeningVideoStep()
    {
        CancelOpeningVideoSearch();
        _openingVideoRow = null;
        _hasSteamRelease = null;
        _blockedBilibiliQuery = null;
        OpeningVideoStep.IsVisible = false;
        OpeningVideoResults.ItemsSource = null;
        SearchStep.IsVisible = AddButton.IsVisible = true;
        BackButton.IsVisible = ManualButton.IsVisible = !IsUpdating;
        StepHeading.Text = IsUpdating ? "搜索游戏信息" : "匹配游戏信息";
        StepNumber.Text = "2 / 2";
        SaveError.IsVisible = false;
        UpdateActions();
        AddButton.Focus();
    }

    private void CancelOpeningVideoSearch()
    {
        var search = _openingVideoSearch;
        _openingVideoSearch = null;
        search?.Cancel();
    }

    private void ChangeOpeningVideoQuery(object? sender, TextChangedEventArgs e)
    {
        if (!OpeningVideoStep.IsVisible || !OpeningVideoQuery.IsEnabled)
            return;

        OpeningVideoResults.IsVisible = false;
        OpeningVideoResults.ItemsSource = null;
        SaveError.IsVisible = false;
        OpeningVideoStatus.Text = "";
        _blockedBilibiliQuery = null;
        UpdateOpeningVideoActions();
    }

    private async void SearchOpeningVideoOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        if (SearchOpeningVideoButton.IsEnabled)
            await SearchOpeningVideosAsync();
    }

    private async void ChangeOpeningVideoSource(object? sender, SelectionChangedEventArgs e)
    {
        if (_openingVideoRow is not null && OpeningVideoStep.IsVisible)
            await SearchOpeningVideosAsync();
    }

    private async void SubmitOpeningVideoSearch(object? sender, RoutedEventArgs e) => await SearchOpeningVideosAsync();

    private async Task SearchOpeningVideosAsync()
    {
        if (_closed || _saving || _library is null
            || _openingVideoRow?.Metadata is not { VndbId: { } vndbId } metadata)
            return;

        var source = OpeningVideoSourcePicker.SelectedIndex == 1 ? OpeningVideoSource.Bilibili : OpeningVideoSource.YouTube;
        string title = metadata.OriginalTitle ?? metadata.Title;
        string? query = OpeningVideoQuery.Text?.Trim();
        bool useDefaultQuery = string.Equals(query, $"{title} OP", StringComparison.Ordinal);
        CancelOpeningVideoSearch();
        using var request = new CancellationTokenSource();
        _openingVideoSearch = request;
        _blockedBilibiliQuery = null;
        OpeningVideoResults.ItemsSource = null;
        OpeningVideoResults.IsVisible = false;
        SaveError.IsVisible = false;
        UpdateOpeningVideoActions();
        try
        {
            if (PackedOpeningVideo.IsChecked != true)
            {
                OpeningVideoStatus.Text = "正在检查 VNDB 记录的 Steam 发行版…";
                bool hasSteam = _hasSteamRelease ?? await _library.HasSteamReleaseAsync(vndbId, request.Token);
                if (_openingVideoSearch != request || _closed)
                    return;
                _hasSteamRelease = hasSteam;
                if (hasSteam)
                {
                    OpeningVideoStatus.Text = "VNDB 已记录 Steam 版。若本地 OP 已封包，勾选上方选项即可搜索视频。";
                    if (!PackedOpeningVideo.IsVisible)
                        OpeningVideoStatus.Text = "VNDB 已记录 Steam 版，可以直接保存游戏信息。";
                    return;
                }
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                OpeningVideoStatus.Text = "请输入视频搜索词。";
                return;
            }

            OpeningVideoStatus.Text = $"正在搜索 {source}…";
            var results = await _library.SearchOpeningVideosAsync(source, title, useDefaultQuery ? null : query, request);
            if (_openingVideoSearch != request || _closed)
                return;

            OpeningVideoResults.ItemsSource = results;
            OpeningVideoResults.IsVisible = results.Length > 0;
            OpeningVideoResults.SelectedItem = results.FirstOrDefault();
            OpeningVideoStatus.Text = results.Length == 0 ? "未找到视频候选。" : $"找到 {results.Length} 条候选。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_openingVideoSearch == request && !_closed)
                OpeningVideoStatus.Text = "视频搜索已取消。";
        }
        catch (BilibiliSearchRejectedException error)
        {
            if (_openingVideoSearch == request && !_closed)
            {
                _blockedBilibiliQuery = error.CanOpenWebSearch ? query : null;
                OpeningVideoStatus.Text = error.Message;
            }
        }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException
                                          or JsonException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            if (_openingVideoSearch == request && !_closed)
                OpeningVideoStatus.Text = error switch
                {
                    OperationCanceledException => "查询超时，可以重试或跳过视频。",
                    HttpRequestException or JsonException or InvalidDataException => "无法确认 VNDB 的 Steam 发行版，可以重试或跳过视频。",
                    _ => error.Message
                };
        }
        finally
        {
            if (_openingVideoSearch == request)
            {
                _openingVideoSearch = null;
                UpdateOpeningVideoActions();
            }
        }
    }

    private void SelectOpeningVideo(object? sender, SelectionChangedEventArgs e)
    {
        var video = OpeningVideoResults.SelectedItem as OpeningVideo;
        OpeningVideoCaption.Text = video?.Title;
        OpeningVideoCaption.IsVisible = video is not null;
        PreviewOpeningVideoButton.Content = video?.Source == OpeningVideoSource.Bilibili ? "在 bilibili 查看" : "在 YouTube 查看";
        OpeningVideoThumbnail.Loader = video is null ? null : async (width, request) =>
            await ScraperCover.DecodeAsync(await OpeningVideos.DownloadThumbnailAsync(video, request.Token), width, request.Token);
        UpdateOpeningVideoActions();
    }

    private void UpdateOpeningVideoActions()
    {
        bool open = OpeningVideoStep.IsVisible;
        SkipOpeningVideoButton.IsVisible = DownloadOpeningVideoButton.IsVisible = open;
        if (!open)
            return;

        bool ready = !_saving;
        bool canSelect = ready && _openingVideoSearch is null;
        bool selected = OpeningVideoResults.SelectedItem is OpeningVideo;
        bool sourceAvailable = _hasSteamRelease != true || PackedOpeningVideo.IsChecked == true;
        OpeningVideoSourcePicker.IsEnabled = ready && sourceAvailable;
        bool canSearch = canSelect && sourceAvailable;
        OpeningVideoQuery.IsEnabled = canSearch;
        OpeningVideoQuery.PlaceholderText = OpeningVideoSourcePicker.SelectedIndex == 1 ? "输入关键词、BV 号或视频链接" : "输入 YouTube 搜索词";
        SearchOpeningVideoButton.IsEnabled = canSearch && !string.IsNullOrWhiteSpace(OpeningVideoQuery.Text);
        OpeningVideoResults.IsEnabled = canSelect;
        PackedOpeningVideo.IsEnabled = ready;
        PreviewOpeningVideoButton.IsVisible = OpeningVideoResults.IsVisible;
        PreviewOpeningVideoButton.IsEnabled = canSelect && selected;
        OpenBilibiliSearchButton.IsVisible = canSelect && _blockedBilibiliQuery is not null;
        BackButton.IsEnabled = ready;
        SkipOpeningVideoButton.IsEnabled = ready && !DuplicateNotice.IsVisible;
        DownloadOpeningVideoButton.IsEnabled = canSelect && selected && !DuplicateNotice.IsVisible;
    }

    private void PreviewOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (OpeningVideoResults.SelectedItem is OpeningVideo video)
            OpenOpeningVideoLink(video.Address);
    }

    private void OpenBilibiliSearch(object? sender, RoutedEventArgs e)
    {
        if (_blockedBilibiliQuery is { } query)
            OpenOpeningVideoLink($"https://search.bilibili.com/all?keyword={Uri.EscapeDataString(query)}");
    }

    private void OpenOpeningVideoLink(string address)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowError(SaveError, error.Message);
        }
    }

    private async void SkipOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (_openingVideoRow is not { } row || !SkipOpeningVideoButton.IsEnabled)
            return;
        CancelOpeningVideoSearch();
        OpeningVideoStatus.Text = "已跳过视频下载。";
        await SaveAsync(row.Title, row);
    }

    private void DownloadOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (_library is null || !DownloadOpeningVideoButton.IsEnabled || _openingVideoRow is not { } row
            || OpeningVideoResults.SelectedItem is not OpeningVideo video)
            return;

        byte[]? cover = _coverBytes;
        Close();
        _ = _library.DownloadAndSaveOpeningVideoAsync(video, row, _targetGameId, _executablePath, cover);
    }
}
