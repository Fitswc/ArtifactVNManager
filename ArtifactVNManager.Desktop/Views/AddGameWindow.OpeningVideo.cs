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
using Avalonia.Threading;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class AddGameWindow
{
    private ScraperSearchRow? _openingVideoRow;
    private CancellationTokenSource? _openingVideoSearch;
    private CancellationTokenSource? _steamTrailerCheck;
    private SteamStoreClient.SteamTrailer? _steamTrailer;
    private string? _blockedBilibiliQuery;

    private bool NeedsOpeningVideoStep(ScraperSearchRow row) => row.Metadata.VndbId is not null && !_targetHasOpeningVideo;

    private async Task EnterOpeningVideoStepAsync(ScraperSearchRow row)
    {
        if (_library is null)
            return;

        _openingVideoRow = row;
        OpeningVideoQuery.Text = $"{row.Metadata.OriginalTitle ?? row.Metadata.Title} OP";
        OpeningVideoSourcePicker.SelectedItem = null;
        SearchStep.IsVisible = ManualButton.IsVisible = AddButton.IsVisible = false;
        OpeningVideoStep.IsVisible = BackButton.IsVisible = true;
        StepHeading.Text = "选择片头视频";
        StepNumber.Text = "3 / 3";
        SaveError.IsVisible = false;
        OpeningVideoStatus.Text = "正在检查 Steam 片头视频，也可先选择 YouTube 或 bilibili。";
        UpdateOpeningVideoActions();
        SkipOpeningVideoButton.Focus();

        using var request = new CancellationTokenSource();
        _steamTrailerCheck = request;
        SteamStoreClient.SteamTrailer? trailer = null;
        string unavailable = "Steam 没有可用的片头视频。可搜索 YouTube 或 bilibili。";
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            request.Token.ThrowIfCancellationRequested();
            ClearGallery();
            await _detailsLoad.WaitAsync(request.Token);
            trailer = await _library.FindSteamOpeningVideoAsync(row.LoadedDetails ?? row.Metadata, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException
                                          or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            unavailable = "暂时无法检查 Steam 片头视频。可搜索 YouTube 或 bilibili。";
            Trace.TraceWarning("Steam opening video lookup failed: {0}", error.Message);
        }
        finally
        {
            if (_steamTrailerCheck == request)
                _steamTrailerCheck = null;
        }

        if (_closed || request.IsCancellationRequested || !OpeningVideoStep.IsVisible)
            return;

        _steamTrailer = trailer;
        SteamOpeningVideoSource.IsEnabled = trailer is not null;
        if (OpeningVideoSourcePicker.SelectedItem is null)
        {
            OpeningVideoSourcePicker.SelectedItem = trailer is null ? YouTubeOpeningVideoSource : SteamOpeningVideoSource;
            if (trailer is null)
                OpeningVideoStatus.Text = unavailable;
        }
    }

    private void LeaveOpeningVideoStep()
    {
        CancelOpeningVideoSearch();
        CancelSteamTrailerCheck();
        _openingVideoRow = null;
        _steamTrailer = null;
        SteamOpeningVideoSource.IsEnabled = false;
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
        var row = SearchResults.SelectedItem as ScraperSearchRow;
        if (row is not null && _coverRequest is null && CoverPreview.Source is null)
            _ = ShowCoverAsync(row);
        _ = ShowGalleryAsync(row);
    }

    private void CancelOpeningVideoSearch()
    {
        var search = _openingVideoSearch;
        _openingVideoSearch = null;
        search?.Cancel();
    }

    private void CancelSteamTrailerCheck() => _steamTrailerCheck?.Cancel();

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

    private void ChangeOpeningVideoSource(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, OpeningVideoSourcePicker) || !OpeningVideoStep.IsVisible)
            return;

        CancelOpeningVideoSearch();
        _blockedBilibiliQuery = null;
        OpeningVideoResults.ItemsSource = null;
        OpeningVideoResults.IsVisible = false;
        SaveError.IsVisible = false;
        OpeningVideoStatus.Text = ReferenceEquals(OpeningVideoSourcePicker.SelectedItem, SteamOpeningVideoSource) && _steamTrailer is not null
            ? "Steam 预告片可用。" : "";
        UpdateOpeningVideoActions();
    }

    private async void SubmitOpeningVideoSearch(object? sender, RoutedEventArgs e) => await SearchOpeningVideosAsync();

    private async Task SearchOpeningVideosAsync()
    {
        if (_closed || _saving || _library is null || _openingVideoRow?.Metadata is not { } metadata
            || OpeningVideoSourcePicker.SelectedItem is null || ReferenceEquals(OpeningVideoSourcePicker.SelectedItem, SteamOpeningVideoSource))
            return;

        var source = ReferenceEquals(OpeningVideoSourcePicker.SelectedItem, BilibiliOpeningVideoSource)
            ? OpeningVideoSource.Bilibili : OpeningVideoSource.YouTube;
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
                OpeningVideoStatus.Text = error is OperationCanceledException
                    ? "查询超时，可以重试或跳过视频。" : error.Message;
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
        bool steam = ReferenceEquals(OpeningVideoSourcePicker.SelectedItem, SteamOpeningVideoSource);
        bool selected = steam ? _steamTrailer is not null : OpeningVideoResults.SelectedItem is OpeningVideo;
        OpeningVideoSourcePicker.IsEnabled = ready;
        bool canSearch = canSelect && !steam && OpeningVideoSourcePicker.SelectedItem is not null;
        OpeningVideoQuery.IsEnabled = canSearch;
        OpeningVideoQuery.PlaceholderText = ReferenceEquals(OpeningVideoSourcePicker.SelectedItem, BilibiliOpeningVideoSource)
            ? "输入关键词、BV 号或视频链接" : "输入 YouTube 搜索词";
        SearchOpeningVideoButton.IsEnabled = canSearch && !string.IsNullOrWhiteSpace(OpeningVideoQuery.Text);
        OpeningVideoResults.IsEnabled = canSelect;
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
        CancelSteamTrailerCheck();
        OpeningVideoStatus.Text = "已跳过视频下载。";
        await SaveAsync(row.Title, row);
    }

    private async void DownloadOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (_library is null || !DownloadOpeningVideoButton.IsEnabled || _openingVideoRow is not { } row)
            return;

        if (ReferenceEquals(OpeningVideoSourcePicker.SelectedItem, SteamOpeningVideoSource) && _steamTrailer is { } trailer)
        {
            await SaveAsync(row.Title, row, trailer);
            return;
        }
        if (OpeningVideoResults.SelectedItem is not OpeningVideo video)
            return;

        // Import first and fetch the OP afterwards, so both sources share the same order.
        await SaveAsync(row.Title, row, pickedVideo: video);
    }
}
