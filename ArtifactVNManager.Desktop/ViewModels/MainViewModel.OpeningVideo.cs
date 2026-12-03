using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using YoutubeDLSharp;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel
{
    private const int MaximumVideoDownloadConcurrency = 8;
    private const string RetryOpeningVideoLabel = "重试片头视频下载";
    private readonly DownloadSlots _videoDownloads = new(AppSettings.DefaultVideoDownloadConcurrency);
    private readonly HashSet<string> _openingDownloads = [];

    public int[] VideoDownloadConcurrencyOptions { get; } = [1, 2, 3, 4, 5, 6, 7, MaximumVideoDownloadConcurrency];
    [ObservableProperty] public partial int VideoDownloadConcurrencyInput { get; set; } = AppSettings.DefaultVideoDownloadConcurrency;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HomeOpeningVideoPath), nameof(HomeVideoPath), nameof(HasHomeVideo), nameof(HomeArtworkPath))]
    public partial bool HomeOpeningVideoEnabled { get; private set; } = true;

    [RelayCommand]
    private async Task ToggleHomeOpeningVideoAsync()
    {
        bool enabled = !HomeOpeningVideoEnabled;
        try
        {
            await SaveSettingsAsync(settings => settings with { HomeOpeningVideoEnabled = enabled });
            if (!enabled)
                HomePlaybackStopRequested?.Invoke(this, EventArgs.Empty);
            HomeOpeningVideoEnabled = enabled;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            OnPropertyChanged(nameof(HomeOpeningVideoEnabled));
            ReportError("无法保存 OP 主页设置", error);
        }
    }

    private readonly SemaphoreSlim _videoToolInstall = new(1);

    internal bool CheckHomeOpeningVideo(string path)
    {
        if (path != HomeOpeningVideoPath)
            return false;

        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            ReportMissingHomeOpeningVideo(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"无法检查 OP 视频文件：{error.Message}");
            return false;
        }
    }

    internal void ReportMissingHomeOpeningVideo(string path)
    {
        if (path != HomeOpeningVideoPath || SelectedGame is not { } game)
            return;

        // Removing a game deletes its OP file as well, and the watcher fires before the library is
        // refreshed; that is expected, not something to warn the player about.
        if (_removingGameIds.Contains(game.Game.Id)
            || LibraryGames.All(card => card.Game.Id != game.Game.Id))
        {
            UpdateHomeOpeningVideoPath(null);
            return;
        }

        UpdateHomeOpeningVideoPath(null);
        Notify($"《{game.Title}》的 OP 视频文件已移动或删除。", NotificationSeverity.Warning);
    }

    private void UpdateHomeOpeningVideoPath(string? path)
    {
        _featuredOpeningVideo = path;
        OnPropertyChanged(nameof(HomeOpeningVideoPath));
        OnPropertyChanged(nameof(HomeVideoPath));
        OnPropertyChanged(nameof(HasHomeVideo));
        OnPropertyChanged(nameof(HomeArtworkPath));
    }

    internal async Task<OpeningVideo[]> SearchOpeningVideosAsync(OpeningVideoSource source, string title, string? query,
        CancellationTokenSource cancellation)
    {
        string ytDlp = await EnsureYtDlpAsync(cancellation);
        return await RunBackgroundAsync($"搜索 {source} 片头视频 · {query ?? title}",
            token => OpeningVideos.SearchAsync(ytDlp, source, title, query, token), cancellation);
    }

    private void QueueBatchOpeningVideos(
        IReadOnlyList<(string Id, string Title, string? VndbId, string ExecutablePath)> imported,
        IReadOnlyDictionary<string, OpeningVideoChoice> choices)
    {
        foreach (var game in imported)
        {
            if (_shutdown.IsCancellationRequested)
                return;
            if (!choices.TryGetValue(game.ExecutablePath, out var choice))
                continue;

            if (choice.Video is { } video)
                _ = DownloadPickedOpeningVideoAsync(game.Id, video, game.Title);
            else if (choice.Steam is { } trailer)
                _ = DownloadSteamOpeningVideoAsync(game.Id, choice.Metadata with { Title = game.Title }, trailer);
        }
    }

    internal Task DownloadPickedOpeningVideoAsync(string gameId, OpeningVideo video, string title) =>
        RunOpeningVideoDownloadAsync(gameId, title, $"下载片头视频 · {title}", "未能保存片头视频",
            (directory, activity, request) => DownloadOpeningVideoAsync(video, directory, activity, request));

    internal Task DownloadSteamOpeningVideoAsync(string gameId, ScrapedGame metadata, SteamStoreClient.SteamTrailer? trailer) =>
        RunOpeningVideoDownloadAsync(gameId, metadata.Title, $"下载 Steam 片头视频 · {metadata.Title}", "无法下载 Steam 片头视频",
            async (directory, activity, request) =>
            {
                var movie = trailer ?? await FindSteamOpeningVideoAsync(metadata, request.Token);
                if (movie is null)
                    return null;

                string path = Path.Combine(directory, "opening" + movie.Extension);
                if (movie.IsStream)
                {
                    var progress = new Progress<double>(value => activity.ReportProgress((int)Math.Round(value * 100)));
                    await Views.OpeningVideoRecorder.RecordAsync(movie.Address, path, progress, request.Token);
                }
                else
                    await _steamStore.DownloadAsync(movie.Address, path, request.Token);
                return path;
            });

    private async Task RunOpeningVideoDownloadAsync(string gameId, string title, string activityTitle, string failureTitle,
        Func<string, BackgroundActivity, CancellationTokenSource, Task<string?>> download, bool isRetry = false)
    {
        using var operation = TryBeginGameDownload(gameId);
        if (operation is null || !_openingDownloads.Add(gameId))
            return;

        var cancellation = operation.Request;
        using var activity = BeginBackgroundActivity($"排队中 · 片头视频 · {title}", cancellation: cancellation);
        bool admitted = false;
        DirectoryInfo? staging = null;
        try
        {
            ClearDownloadRetries(gameId, RetryOpeningVideoLabel);
            var token = cancellation.Token;
            if (isRetry && await Task.Run(() => HasOpeningVideo(gameId), token))
                return;
            await _videoDownloads.WaitAsync(token);
            admitted = true;
            token.ThrowIfCancellationRequested();
            activity.Title = activityTitle;
            staging = Directory.CreateDirectory(Path.Combine(_databases.Paths.MediaDirectory, "pending", Guid.NewGuid().ToString("N")));
            string? source = await download(staging.FullName, activity, cancellation);
            if (source is null || !await Task.Run(() => _gameRepository.TryStoreOpeningVideo(gameId, source), token))
                return;

            if (SelectedGame?.Game.Id == gameId)
            {
                string? stored = await Task.Run(() => _gameRepository.FindOpeningVideo(gameId), token);
                if (SelectedGame?.Game.Id == gameId)
                    UpdateHomeOpeningVideoPath(stored);
            }
            activity.ReportProgress(100);
            //Notify($"片头视频已保存 · {title}", NotificationSeverity.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_shutdown.IsCancellationRequested && !_removingGameIds.Contains(gameId))
                Notify($"片头视频下载已取消 · {title}", NotificationSeverity.Information);
        }
        catch (OperationCanceledException)
        {
            NotifyDownloadFailure(gameId, RetryOpeningVideoLabel, $"片头视频下载超时 · {title}",
                NotificationSeverity.Error, RetryAsync);
        }
        catch (Exception error)
        {
            NotifyDownloadFailure(gameId, RetryOpeningVideoLabel, $"{failureTitle} · {title}。{error.Message}",
                NotificationSeverity.Error, RetryAsync);
        }
        finally
        {
            try
            {
                staging?.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Cannot clean up OP download: {0}", error.Message);
            }
            finally
            {
                _openingDownloads.Remove(gameId);
                if (admitted)
                    _videoDownloads.Release();
            }
        }

        return;

        Task RetryAsync() => RunOpeningVideoDownloadAsync(gameId, title, activityTitle, failureTitle, download, isRetry: true);
    }

    private async Task<string?> DownloadOpeningVideoAsync(OpeningVideo video, string stagingDirectory,
        BackgroundActivity activity, CancellationTokenSource cancellation)
    {
        string ytDlp = await EnsureYtDlpAsync(cancellation);
        string? ffmpeg = _openingVideos.FindFfmpeg();
        if (ffmpeg is null && video.NeedsFfmpeg)
            ffmpeg = await EnsureVideoToolAsync("FFmpeg", _openingVideos.FindFfmpeg, _openingVideos.InstallFfmpegAsync, cancellation);

        var progress = ObserveVideoProgress(activity);
        return await OpeningVideos.DownloadAsync(ytDlp, ffmpeg, video, stagingDirectory, progress, cancellation.Token);
    }

    private static Progress<DownloadProgress> ObserveVideoProgress(BackgroundActivity activity) => new(update => activity.ReportProgress(
        update.State == DownloadState.Downloading && float.IsFinite(update.Progress)
            ? (int)Math.Clamp(update.Progress * 100, 0, 99)
            : null));

    private async Task<string> EnsureYtDlpAsync(CancellationTokenSource cancellation)
    {
        string ytDlp = await EnsureVideoToolAsync("yt-dlp", _openingVideos.FindYtDlp,
            _openingVideos.InstallYtDlpAsync, cancellation);

        // High-resolution OP streams are video-only and need ffmpeg to merge with the audio track,
        // so install it together with yt-dlp instead of waiting for a video that happens to lack a
        // combined stream. A failed download here must not block searching or downloading.
        if (_openingVideos.FindFfmpeg() is null)
        {
            try
            {
                await EnsureVideoToolAsync("FFmpeg", _openingVideos.FindFfmpeg,
                    _openingVideos.InstallFfmpegAsync, cancellation);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // EnsureVideoToolAsync already reported the failure; keep going without ffmpeg so
                // the user still gets the combined-stream fallback.
            }
        }

        return ytDlp;
    }

    private async Task<string> EnsureVideoToolAsync(string name, Func<string?> find,
        Func<IProgress<int?>, CancellationToken, Task<string>> install, CancellationTokenSource cancellation)
    {
        if (find() is { } existing)
            return existing;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown, cancellation.Token);
        await _videoToolInstall.WaitAsync(request.Token);
        try
        {
            if (find() is { } installed)
                return installed;

            string title = $"安装 {name}";
            using var activity = BeginBackgroundActivity(title, cancellation: cancellation);
            var progress = new Progress<int?>(activity.ReportProgress);
            string path = await RunBackgroundAsync(title, token => install(progress, token),
                cancellation, showActivity: false);
            Notify($"{name} 已安装。", NotificationSeverity.Information);
            return path;
        }
        finally
        {
            _videoToolInstall.Release();
        }
    }
}

internal sealed record OpeningVideoChoice(
    ScrapedGame Metadata,
    SteamStoreClient.SteamTrailer? Steam = null,
    OpeningVideo? Video = null);
