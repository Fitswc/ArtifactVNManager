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
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class AddGameWindow
{
    private ScraperSearchRow? _openingVideoRow;
    private ScrapedGame? _openingVideoGame;
    private const string CheckingSteamStatus = "正在检查 Steam OP...也可选择 YouTube 或 Bilibili。";
    private const string NoSteamStatus = "Steam 没有可用的OP。可搜索 YouTube 或 Bilibili。";
    private string? _openingVideoQueryText;
    private OpeningVideo? _previewedOpeningVideo;
    private CancellationTokenSource? _openingVideoSearch;
    private CancellationTokenSource? _steamTrailerCheck;
    private SteamStoreClient.SteamTrailer? _steamTrailer;
    private string? _blockedBilibiliQuery;

    private bool NeedsOpeningVideoStep => _library?.HomeOpeningVideoEnabled == true && !_targetHasOpeningVideo;

    private async Task EnterOpeningVideoStepAsync(ScrapedGame metadata, BatchOpeningVideoRow? batchRow = null)
    {
        if (_closed || _library?.HomeOpeningVideoEnabled != true)
            return;

        CancelOpeningVideoSearch();
        CancelSteamTrailerCheck();
        ClearOpeningVideoResults();
        _openingVideoGame = metadata;
        _steamTrailer = batchRow?.SteamTrailer;
        OpeningVideoStep.SteamOpeningVideoSource.IsEnabled = _steamTrailer is not null;
        _blockedBilibiliQuery = null;
        var cached = batchRow?.Search;
        OpeningVideoStep.OpeningVideoSourcePicker.SelectedIndex = cached?.SourceIndex ?? -1;
        _openingVideoQueryText = cached?.Query ?? $"{metadata.OriginalTitle ?? metadata.Title} OP";
        OpeningVideoStep.OpeningVideoQuery.Text = _openingVideoQueryText;
        _blockedBilibiliQuery = cached?.BlockedBilibiliQuery;
        if (cached?.Results is { } results)
            ShowOpeningVideoResults(results, cached.SelectedVideo);
        SearchStep.IsVisible = ManualButton.IsVisible = AddButton.IsVisible = false;
        OpeningVideoStep.IsVisible = true;
        BackButton.IsVisible = batchRow is null;
        StepHeading.Text = batchRow is null ? "选择OP" : "批量选择OP";
        if (batchRow is null)
            StepNumber.Text = "3 / 3";
        SaveError.IsVisible = false;
        OpeningVideoStep.OpeningVideoStatus.Text = cached?.Status ?? CheckingSteamStatus;
        UpdateOpeningVideoActions();
        if (batchRow is null)
            SkipOpeningVideoButton.Focus();
        else if (batchRow.SteamChecked)
        {
            ApplySteamOpeningVideo(batchRow.SteamTrailer, NoSteamStatus);
            return;
        }

        using var request = new CancellationTokenSource();
        _steamTrailerCheck = request;
        SteamStoreClient.SteamTrailer? trailer = null;
        string unavailable = NoSteamStatus;
        try
        {
            if (batchRow is null)
                await Dispatcher.Yield(DispatcherPriority.Background);
            else
                await Task.Delay(120, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (batchRow is null)
            {
                ClearGallery();
                await _detailsLoad.WaitAsync(request.Token);
            }
            trailer = await _library.FindSteamOpeningVideoAsync(_openingVideoRow?.Metadata ?? metadata, request.Token);
            if (batchRow is not null && !request.IsCancellationRequested)
            {
                batchRow.SteamChecked = true;
                batchRow.SteamTrailer = trailer;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException
                                          or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            unavailable = "暂时无法检查 Steam OP。可搜索 YouTube 或 Bilibili。";
            Trace.TraceWarning("Steam opening video lookup failed: {0}", error.Message);
        }
        finally
        {
            if (_steamTrailerCheck == request)
                _steamTrailerCheck = null;
        }

        if (_closed || request.IsCancellationRequested || !OpeningVideoStep.IsVisible)
            return;

        ApplySteamOpeningVideo(trailer, unavailable);
    }

    private void ApplySteamOpeningVideo(SteamStoreClient.SteamTrailer? trailer, string unavailable)
    {
        _steamTrailer = trailer;
        OpeningVideoStep.SteamOpeningVideoSource.IsEnabled = trailer is not null;
        if (OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem is null)
        {
            OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem = trailer is null ? OpeningVideoStep.YouTubeOpeningVideoSource : OpeningVideoStep.SteamOpeningVideoSource;
            if (trailer is null)
                OpeningVideoStep.OpeningVideoStatus.Text = unavailable;
        }
        else if (OpeningVideoStep.OpeningVideoStatus.Text == CheckingSteamStatus)
            OpeningVideoStep.OpeningVideoStatus.Text = trailer is null ? unavailable : "Steam 预告片可用。";
        UpdateOpeningVideoActions();
    }

    private void LeaveOpeningVideoStep()
    {
        CancelOpeningVideoSearch();
        CancelSteamTrailerCheck();
        _openingVideoRow = null;
        _openingVideoGame = null;
        _steamTrailer = null;
        OpeningVideoStep.SteamOpeningVideoSource.IsEnabled = false;
        _blockedBilibiliQuery = null;
        OpeningVideoStep.IsVisible = false;
        ClearOpeningVideoResults();
        SearchStep.IsVisible = AddButton.IsVisible = true;
        BackButton.IsVisible = ManualButton.IsVisible = !IsUpdating;
        StepHeading.Text = IsUpdating ? "搜索游戏信息" : "匹配游戏信息";
        StepNumber.Text = "2 / 2";
        SaveError.IsVisible = false;
        UpdateActions();
        AddButton.Focus();
        var row = SearchStep.SearchResults.SelectedItem as ScraperSearchRow;
        if (row is not null && _coverRequest is null && SearchStep.PreviewPane.CoverPreview.Source is null)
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

    internal void ChangeOpeningVideoQuery(object? sender, TextChangedEventArgs e)
    {
        if (!OpeningVideoStep.IsVisible || !OpeningVideoStep.OpeningVideoQuery.IsEnabled || OpeningVideoStep.OpeningVideoQuery.Text == _openingVideoQueryText)
            return;

        _openingVideoQueryText = OpeningVideoStep.OpeningVideoQuery.Text;
        ClearOpeningVideoResults();
        SaveError.IsVisible = false;
        OpeningVideoStep.OpeningVideoStatus.Text = "";
        _blockedBilibiliQuery = null;
        UpdateOpeningVideoActions();
    }

    internal async void SearchOpeningVideoOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        if (OpeningVideoStep.SearchOpeningVideoButton.IsEnabled)
            await SearchOpeningVideosAsync();
    }

    internal void ChangeOpeningVideoSource(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, OpeningVideoStep.OpeningVideoSourcePicker) || !OpeningVideoStep.IsVisible)
            return;

        CancelOpeningVideoSearch();
        _blockedBilibiliQuery = null;
        ClearOpeningVideoResults();
        SaveError.IsVisible = false;
        OpeningVideoStep.OpeningVideoStatus.Text = ReferenceEquals(OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem, OpeningVideoStep.SteamOpeningVideoSource) && _steamTrailer is not null
            ? "Steam 预告片可用。但是下载较慢" : "";
        UpdateOpeningVideoActions();
    }

    internal async void SubmitOpeningVideoSearch(object? sender, RoutedEventArgs e) => await SearchOpeningVideosAsync();

    private async Task SearchOpeningVideosAsync()
    {
        if (_closed || _saving || _library is null || (_openingVideoRow?.Metadata ?? _openingVideoGame) is not { } metadata
            || OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem is null || ReferenceEquals(OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem, OpeningVideoStep.SteamOpeningVideoSource))
            return;

        var source = ReferenceEquals(OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem, OpeningVideoStep.BilibiliOpeningVideoSource)
            ? OpeningVideoSource.Bilibili : OpeningVideoSource.YouTube;
        string title = metadata.OriginalTitle ?? metadata.Title;
        string? query = OpeningVideoStep.OpeningVideoQuery.Text?.Trim();
        bool useDefaultQuery = string.Equals(query, $"{title} OP", StringComparison.Ordinal);
        CancelOpeningVideoSearch();
        using var request = new CancellationTokenSource();
        _openingVideoSearch = request;
        _blockedBilibiliQuery = null;
        ClearOpeningVideoResults();
        SaveError.IsVisible = false;
        UpdateOpeningVideoActions();
        try
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                OpeningVideoStep.OpeningVideoStatus.Text = "请输入视频搜索词。";
                return;
            }

            OpeningVideoStep.OpeningVideoStatus.Text = $"正在搜索 {source}…";
            var results = await _library.SearchOpeningVideosAsync(source, title, useDefaultQuery ? null : query, request);
            if (_openingVideoSearch != request || _closed)
                return;

            ShowOpeningVideoResults(results, results.FirstOrDefault());
            OpeningVideoStep.OpeningVideoStatus.Text = results.Length == 0 ? "未找到视频候选。" : $"找到 {results.Length} 条候选。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_openingVideoSearch == request && !_closed)
                OpeningVideoStep.OpeningVideoStatus.Text = "视频搜索已取消。";
        }
        catch (BilibiliSearchRejectedException error)
        {
            if (_openingVideoSearch == request && !_closed)
            {
                _blockedBilibiliQuery = error.CanOpenWebSearch ? query : null;
                OpeningVideoStep.OpeningVideoStatus.Text = error.Message;
            }
        }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException
                                          or JsonException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            if (_openingVideoSearch == request && !_closed)
                OpeningVideoStep.OpeningVideoStatus.Text = error is OperationCanceledException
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

    internal void SelectOpeningVideo(object? sender, SelectionChangedEventArgs e)
    {
        ShowOpeningVideoPreview((OpeningVideoStep.OpeningVideoResults.SelectedItem as OpeningVideoCandidate)?.Video);
        UpdateOpeningVideoActions();
    }

    private void ClearOpeningVideoResults()
    {
        OpeningVideoStep.OpeningVideoResults.SelectedItem = null;
        OpeningVideoStep.OpeningVideoResults.ItemsSource = null;
        OpeningVideoStep.OpeningVideoResults.IsVisible = false;
        ShowOpeningVideoPreview(null);
    }

    private void ShowOpeningVideoResults(OpeningVideo[] videos, OpeningVideo? selected)
    {
        var candidates = videos.Select(video => new OpeningVideoCandidate(video)
            { IsChosen = video == _activeBatchOpeningGame?.Choice?.Video }).ToArray();
        OpeningVideoStep.OpeningVideoResults.ItemsSource = candidates;
        OpeningVideoStep.OpeningVideoResults.IsVisible = candidates.Length > 0;
        var candidate = candidates.FirstOrDefault(item => item.Video == selected);
        OpeningVideoStep.OpeningVideoResults.SelectedItem = candidate;
        ShowOpeningVideoPreview(candidate?.Video);
        UpdateOpeningVideoActions();
    }

    private void ShowOpeningVideoPreview(OpeningVideo? video)
    {
        if (video is not null && video == _previewedOpeningVideo)
            return;

        _previewedOpeningVideo = video;
        OpeningVideoStep.OpeningVideoCaption.Text = video?.Title;
        OpeningVideoStep.OpeningVideoCaption.IsVisible = video is not null;
        OpeningVideoStep.PreviewOpeningVideoButton.Content = video?.Source == OpeningVideoSource.Bilibili ? "在 bilibili 查看" : "在 YouTube 查看";
        OpeningVideoStep.OpeningVideoThumbnail.Loader = video?.Thumbnail is { } thumbnail
            ? _artworkPreviews.GetLoader((video.Source, thumbnail), token => OpeningVideos.DownloadThumbnailAsync(video, token))
            : null;
    }

    private void UpdateOpeningVideoActions()
    {
        bool open = OpeningVideoStep.IsVisible;
        bool batch = _batchOpeningGames is not null;
        SkipOpeningVideoButton.IsVisible = open;
        DownloadOpeningVideoButton.IsVisible = open && !batch;
        if (!open)
            return;

        bool ready = !_saving;
        bool canSelect = ready && _openingVideoSearch is null;
        bool steam = ReferenceEquals(OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem, OpeningVideoStep.SteamOpeningVideoSource);
        bool steamAvailable = steam && _steamTrailer is not null;
        bool selected = steam ? steamAvailable : OpeningVideoStep.OpeningVideoResults.SelectedItem is OpeningVideoCandidate;
        OpeningVideoStep.SteamOpeningVideoIcon.IsVisible = steamAvailable;
        OpeningVideoStep.OpeningVideoThumbnail.IsVisible = !steamAvailable;
        OpeningVideoStep.OpeningVideoPlaceholder.IsVisible = !steamAvailable && _previewedOpeningVideo is null;
        OpeningVideoStep.SteamOpeningVideoCheckBox.IsVisible = batch && steamAvailable;
        OpeningVideoStep.SteamOpeningVideoCheckBox.IsChecked = _activeBatchOpeningGame?.Choice?.Steam is not null;
        OpeningVideoStep.OpeningVideoSourcePicker.IsEnabled = ready;
        bool canSearch = canSelect && !steam && OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem is not null;
        OpeningVideoStep.OpeningVideoQuery.IsEnabled = canSearch;
        OpeningVideoStep.OpeningVideoQuery.PlaceholderText = ReferenceEquals(OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem, OpeningVideoStep.BilibiliOpeningVideoSource)
            ? "输入关键词、BV 号或视频链接" : "输入 YouTube 搜索词";
        OpeningVideoStep.SearchOpeningVideoButton.IsEnabled = canSearch && !string.IsNullOrWhiteSpace(OpeningVideoStep.OpeningVideoQuery.Text);
        OpeningVideoStep.OpeningVideoResults.IsEnabled = canSelect;
        OpeningVideoStep.PreviewOpeningVideoButton.IsVisible = OpeningVideoStep.OpeningVideoResults.IsVisible;
        OpeningVideoStep.PreviewOpeningVideoButton.IsEnabled = canSelect && selected;
        OpeningVideoStep.OpenBilibiliSearchButton.IsVisible = canSelect && _blockedBilibiliQuery is not null;
        BackButton.IsEnabled = ready;
        SkipOpeningVideoButton.IsEnabled = ready && !DuplicateNotice.IsVisible;
        DownloadOpeningVideoButton.IsEnabled = !batch && canSelect && selected && !DuplicateNotice.IsVisible;
    }

    internal void PreviewOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (OpeningVideoStep.OpeningVideoResults.SelectedItem is OpeningVideoCandidate { Video: var video })
            OpenOpeningVideoLink(video.Address);
    }

    internal void OpenBilibiliSearch(object? sender, RoutedEventArgs e)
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
        if (!SkipOpeningVideoButton.IsEnabled)
            return;
        await FinishOpeningVideoSelectionAsync(null);
    }

    private async void DownloadOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (!DownloadOpeningVideoButton.IsEnabled || (_openingVideoRow?.Metadata ?? _openingVideoGame) is not { } metadata)
            return;

        if (ReferenceEquals(OpeningVideoStep.OpeningVideoSourcePicker.SelectedItem, OpeningVideoStep.SteamOpeningVideoSource) && _steamTrailer is { } trailer)
            await FinishOpeningVideoSelectionAsync(new OpeningVideoChoice(metadata, Steam: trailer));
        else if (OpeningVideoStep.OpeningVideoResults.SelectedItem is OpeningVideoCandidate { Video: var video })
            await FinishOpeningVideoSelectionAsync(new OpeningVideoChoice(metadata, Video: video));
    }

    private async Task FinishOpeningVideoSelectionAsync(OpeningVideoChoice? choice)
    {
        if (_batchOpeningGames is not null)
        {
            SetBatchOpeningVideoChoice(null, skip: true);
            return;
        }

        CancelOpeningVideoSearch();
        CancelSteamTrailerCheck();
        if (_openingVideoGame is { } game)
        {
            if (choice is null)
                OpeningVideoStep.OpeningVideoStatus.Text = "已跳过视频下载。";
            await SaveAsync(_openingVideoRow?.Title ?? game.Title, _openingVideoRow, choice);
        }
    }
}
