using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using YoutubeDLSharp;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel
{
    private readonly SemaphoreSlim _videoToolInstall = new(1);

    internal void ReportMissingHomeOpeningVideo(string path)
    {
        if (path != HomeOpeningVideoPath || SelectedGame is not { } game)
            return;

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

    // The game is already in the library by the time this runs, so the OP is attached afterwards.
    internal async Task DownloadPickedOpeningVideoAsync(string gameId, OpeningVideo video, string title)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown);
        _openingDownloads[gameId] = cancellation;
        DirectoryInfo? staging = null;
        try
        {
            staging = Directory.CreateTempSubdirectory("ArtifactVNManager-OP-");
            string videoPath = await DownloadOpeningVideoAsync(video, staging.FullName, cancellation);
            string source = videoPath;
            if (await Task.Run(() => _gameRepository.TryStoreOpeningVideo(gameId, source), cancellation.Token))
            {
                string? stored = await Task.Run(() => _gameRepository.FindOpeningVideo(gameId), cancellation.Token);
                if (SelectedGame?.Game.Id == gameId)
                    UpdateHomeOpeningVideoPath(stored);
            }

            await RefreshLibraryAsync();
            Notify($"片头视频已保存 · {title}", NotificationSeverity.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_shutdown.IsCancellationRequested)
                Notify($"片头视频下载已取消 · {title}", NotificationSeverity.Information);
        }
        catch (OperationCanceledException)
        {
            Notify($"片头视频下载超时 · {title}");
        }
        catch (Exception error)
        {
            Notify($"未能保存片头视频 · {title}。{error.Message}");
        }
        finally
        {
            if (_openingDownloads.TryGetValue(gameId, out var current) && ReferenceEquals(current, cancellation))
                _openingDownloads.Remove(gameId);

            try
            {
                staging?.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Cannot clean up OP download: {0}", error.Message);
            }
        }
    }

    private async Task<string> DownloadOpeningVideoAsync(OpeningVideo video, string stagingDirectory,
        CancellationTokenSource cancellation)
    {
        string ytDlp = await EnsureYtDlpAsync(cancellation);
        string? ffmpeg = _openingVideos.FindFfmpeg();
        if (ffmpeg is null && video.NeedsFfmpeg)
            ffmpeg = await EnsureVideoToolAsync("FFmpeg", _openingVideos.FindFfmpeg, _openingVideos.InstallFfmpegAsync, cancellation);

        string title = $"下载片头视频 · {video.Title}";
        using var activity = BeginBackgroundActivity(title, cancellation: cancellation);
        var progress = ObserveVideoProgress(activity);
        return await RunBackgroundAsync(title, token => OpeningVideos.DownloadAsync(ytDlp, ffmpeg, video, stagingDirectory, progress, token),
            cancellation, showActivity: false);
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
