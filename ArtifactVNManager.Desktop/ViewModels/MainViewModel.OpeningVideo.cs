using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    private const string RetryOpeningVideoLabel = "重试OP视频下载";
    private const string OpeningVideoRequestFile = "opening-request.json";
    private readonly DownloadSlots _videoDownloads = new(AppSettings.DefaultVideoDownloadConcurrency);
    private readonly HashSet<string> _openingDownloads = [];

    public int[] VideoDownloadConcurrencyOptions { get; } = [1, 2, 3, 4, 5, 6, 7, MaximumVideoDownloadConcurrency];
    [ObservableProperty] public partial int VideoDownloadConcurrencyInput { get; set; } = AppSettings.DefaultVideoDownloadConcurrency;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HomeOpeningVideoPath), nameof(HomeVideoPath), nameof(HasHomeVideo), nameof(ShowsHomeVideo), nameof(HomeArtworkPath))]
    public partial bool HomeOpeningVideoEnabled { get; private set; } = true;

    public HomeVideoEndOption[] HomeVideoEndOptions { get; } =
    [
        new("rotate", "轮换下一款游戏"),
        new("loop", "OP 循环播放"),
        new("banner", "切换到 Banner 图片")
    ];

    [ObservableProperty] public partial HomeVideoEndOption? SelectedHomeVideoEndOption { get; set; }
    [ObservableProperty] public partial string HomeVideoEndBehavior { get; private set; } = "loop";

    // Set when the OP ends on the banner behavior; the hero falls back to the artwork that the
    // video would otherwise cover. Cleared by the next featured game.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HomeArtworkPath), nameof(ShowsHomeVideo))]
    public partial bool ShowHomeBanner { get; private set; }

    internal void ShowBannerInsteadOfVideo() => ShowHomeBanner = true;

    public VideoDecodeOption[] VideoDecodeModeOptions { get; } =
    [
        new("auto", "自动"),
        new("fast", "快速（非严格解码）")
    ];

    [ObservableProperty] public partial VideoDecodeOption? SelectedVideoDecodeMode { get; set; }
    [ObservableProperty] public partial string VideoDecodeMode { get; private set; } = "auto";

    public int[] YtDlpConcurrentFragmentsOptions { get; } = [1, 2, 3, 4];
    [ObservableProperty] public partial int SelectedYtDlpConcurrentFragments { get; set; } = AppSettings.DefaultYtDlpConcurrentFragments;
    [ObservableProperty] public partial int YtDlpConcurrentFragments { get; private set; } = AppSettings.DefaultYtDlpConcurrentFragments;

    partial void OnSelectedYtDlpConcurrentFragmentsChanged(int value)
    {
        if (!IsReady || value == YtDlpConcurrentFragments)
            return;

        SaveYtDlpConcurrentFragmentsCommand.Execute(value);
    }

    [RelayCommand]
    private async Task SaveYtDlpConcurrentFragmentsAsync(int value)
    {
        value = Math.Clamp(value, 1, 4);
        if (await TrySaveSettingsAsync(NotificationPriority.YtDlpConcurrentFragmentsSaveFailed, settings => settings with { YtDlpConcurrentFragments = value },
                "无法保存并发分片设置", () => SelectedYtDlpConcurrentFragments = YtDlpConcurrentFragments))
            YtDlpConcurrentFragments = value;
    }

    public int[] HlsSegmentConcurrencyOptions { get; } = [1, 2, 3, 4, 5, 6, 7, 8];
    [ObservableProperty] public partial int SelectedHlsSegmentConcurrency { get; set; } = AppSettings.DefaultHlsSegmentConcurrency;
    [ObservableProperty] public partial int HlsSegmentConcurrency { get; private set; } = AppSettings.DefaultHlsSegmentConcurrency;

    partial void OnSelectedHlsSegmentConcurrencyChanged(int value)
    {
        if (!IsReady || value == HlsSegmentConcurrency)
            return;

        SaveHlsSegmentConcurrencyCommand.Execute(value);
    }

    [RelayCommand]
    private async Task SaveHlsSegmentConcurrencyAsync(int value)
    {
        value = Math.Clamp(value, 1, 8);
        if (await TrySaveSettingsAsync(NotificationPriority.HlsSegmentConcurrencySaveFailed, settings => settings with { HlsSegmentConcurrency = value },
                "无法保存 HLS 分段并发设置", () => SelectedHlsSegmentConcurrency = HlsSegmentConcurrency))
            HlsSegmentConcurrency = value;
    }

    partial void OnSelectedVideoDecodeModeChanged(VideoDecodeOption? value)
    {
        if (!IsReady || value is null || value.Id == VideoDecodeMode)
            return;

        SaveVideoDecodeModeCommand.Execute(value);
    }

    [RelayCommand]
    private async Task SaveVideoDecodeModeAsync(VideoDecodeOption choice)
    {
        if (await TrySaveSettingsAsync(NotificationPriority.VideoDecodeModeSaveFailed, settings => settings with { VideoDecodeMode = choice.Id },
                "无法保存视频解码方式",
                () => SelectedVideoDecodeMode = VideoDecodeModeOptions.FirstOrDefault(option => option.Id == VideoDecodeMode)))
            VideoDecodeMode = choice.Id;
    }

    partial void OnSelectedHomeVideoEndOptionChanged(HomeVideoEndOption? value)
    {
        if (!IsReady || value is null || value.Id == HomeVideoEndBehavior)
            return;

        SaveHomeVideoEndBehaviorCommand.Execute(value);
    }

    [RelayCommand]
    private async Task SaveHomeVideoEndBehaviorAsync(HomeVideoEndOption choice)
    {
        if (await TrySaveSettingsAsync(NotificationPriority.OpeningVideoEndBehaviorSaveFailed, settings => settings with { HomeVideoEndBehavior = choice.Id },
                "无法保存 OP 结束行为",
                () => SelectedHomeVideoEndOption = HomeVideoEndOptions.FirstOrDefault(option => option.Id == HomeVideoEndBehavior)))
            HomeVideoEndBehavior = choice.Id;
    }

    [RelayCommand]
    private async Task ToggleHomeOpeningVideoAsync()
    {
        bool enabled = !HomeOpeningVideoEnabled;
        try
        {
            await SaveSettingsAsync(settings => settings with { HomeOpeningVideoEnabled = enabled });
            HomeOpeningVideoEnabled = enabled;
            if (!enabled && HomePlaybackStopRequested is { } stopPlayback)
                await stopPlayback();
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            OnPropertyChanged(nameof(HomeOpeningVideoEnabled));
            ReportError(NotificationPriority.OpeningVideoSettingsSaveFailed, "无法保存 OP 主页设置", error);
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
        Notify($"《{game.Title}》的 OP 视频文件已移动或删除。", NotificationSeverity.Warning, rule: NotificationPriority.OpeningVideoFileMissing);
    }

    private void UpdateHomeOpeningVideoPath(string? path)
    {
        _featuredOpeningVideo = path;
        OnPropertyChanged(nameof(HomeOpeningVideoPath));
        OnPropertyChanged(nameof(HomeVideoPath));
        OnPropertyChanged(nameof(HasHomeVideo));
        OnPropertyChanged(nameof(ShowsHomeVideo));
        OnPropertyChanged(nameof(HomeArtworkPath));
    }

    internal async Task<OpeningVideo[]> SearchOpeningVideosAsync(OpeningVideoSource source, string title, string? query,
        CancellationTokenSource cancellation)
    {
        string ytDlp = await EnsureYtDlpAsync(cancellation);
        return await RunBackgroundAsync(ActivityPriority.SearchOpeningVideo, $"搜索 {source} OP · {query ?? title}",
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
                _ = DownloadSteamOpeningVideoAsync(game.Id, trailer, game.Title);
        }
    }

    internal Task DownloadPickedOpeningVideoAsync(string gameId, OpeningVideo video, string title) =>
        RunOpeningVideoDownloadAsync(gameId, title, new PendingOpeningVideo(Video: video));

    internal Task DownloadSteamOpeningVideoAsync(string gameId, SteamStoreClient.SteamTrailer trailer, string title) =>
        RunOpeningVideoDownloadAsync(gameId, title, new PendingOpeningVideo(Steam: trailer));

    private string OpeningVideoStagingRoot => Path.Combine(_databases.Paths.MediaDirectory, "pending");

    private void ResumeOpeningVideoDownloads()
    {
        try
        {
            if (!Directory.Exists(OpeningVideoStagingRoot))
                return;

            var games = LibraryGames.ToDictionary(card => card.Game.Id);
            foreach (string directory in Directory.EnumerateDirectories(OpeningVideoStagingRoot))
            {
                if (_shutdown.IsCancellationRequested)
                    return;
                if (games.TryGetValue(Path.GetFileName(directory), out var card)
                    && File.Exists(Path.Combine(directory, OpeningVideoRequestFile)))
                    _ = RunOpeningVideoDownloadAsync(card.Game.Id, card.Title, pending: null);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportError(NotificationPriority.OpeningVideoResumeFailed, "无法恢复OP视频下载", error);
        }
    }

    private async Task RunOpeningVideoDownloadAsync(string gameId, string title, PendingOpeningVideo? pending)
    {
        using var userCancellation = new CancellationTokenSource();
        using var operation = TryBeginGameDownload(gameId, userCancellation.Token);
        if (operation is null || !_openingDownloads.Add(gameId))
            return;

        var cancellation = operation.Request;
        using var activity = BeginBackgroundActivity($"排队中 · 片头视频 · {title}", cancellation: userCancellation,
            priority: ActivityPriority.DownloadOpeningVideo);
        bool admitted = false;
        string? staging = null;
        FileStream? lease = null;
        Task? cancelRequestCleanup = null;
        try
        {
            ClearDownloadRetries(gameId, RetryOpeningVideoLabel);
            if (!Guid.TryParseExact(gameId, "N", out _))
                throw new ArgumentException("游戏编号无效。", nameof(gameId));

            var token = cancellation.Token;
            // 已接收的下载先在后台持久化，退出时可以恢复，主动取消时由清理流程移除。
            var prepared = await Task.Run(() =>
            {
                string root = OpeningVideoStagingRoot;
                string leases = Path.Combine(root, ".leases");
                Directory.CreateDirectory(leases);
                lease = new FileStream(Path.Combine(leases, gameId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                string directory = Path.Combine(root, gameId);
                if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("OP视频暂存目录不能是链接。");
                staging = directory;
                string requestPath = Path.Combine(directory, OpeningVideoRequestFile);
                var jsonType = OpeningVideoDownloadJsonContext.Default.PendingOpeningVideo;
                var saved = File.Exists(requestPath)
                    ? JsonSerializer.Deserialize(File.ReadAllBytes(requestPath), jsonType)
                    : null;
                var request = pending ?? saved ?? throw new InvalidDataException("找不到有效的OP视频下载记录。");
                if (request != saved)
                {
                    if (Directory.Exists(directory))
                        Directory.Delete(directory, recursive: true);
                    Directory.CreateDirectory(directory);
                    string temporary = requestPath + ".tmp";
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(output, request, jsonType);
                        output.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, requestPath);
                }
                return (Directory: directory, RequestPath: requestPath, Request: request);
            });
            pending = prepared.Request;

            await using var cancelRequest = userCancellation.Token.Register(() =>
            {
                cancelRequestCleanup = Task.Run(() =>
                {
                    try
                    {
                        File.Delete(prepared.RequestPath);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Cannot cancel the saved OP request: {error.Message}");
                    }
                });
            });
            if (await Task.Run(() => HasOpeningVideo(gameId), token))
                return;
            await _videoDownloads.WaitAsync(token);
            admitted = true;
            token.ThrowIfCancellationRequested();
            activity.Rename(pending.Steam is null ? $"下载片OP视频 · {title}" : $"下载 Steam OP视频 · {title}");
            string source = pending.Video is { } video
                ? await DownloadOpeningVideoAsync(video, prepared.Directory, activity, cancellation)
                : await DownloadSteamTrailerAsync(pending.Steam, prepared.Directory, activity, token);
            if (!await Task.Run(() => _gameRepository.TryStoreOpeningVideo(gameId, source), token))
                return;

            if (SelectedGame?.Game.Id == gameId)
            {
                string? stored = await Task.Run(() => _gameRepository.FindOpeningVideo(gameId), token);
                if (SelectedGame?.Game.Id == gameId)
                    UpdateHomeOpeningVideoPath(stored);
            }
            activity.ReportProgress(100);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_shutdown.IsCancellationRequested && !_removingGameIds.Contains(gameId))
                Notify($"OP视频下载已取消 · {title}", NotificationSeverity.Information,
                    rule: NotificationPriority.OpeningVideoDownloadCancelled);
        }
        catch (OperationCanceledException)
        {
            NotifyDownloadFailure(NotificationPriority.OpeningVideoDownloadTimedOut, gameId, RetryOpeningVideoLabel, $"OP视频下载超时 · {title}",
                NotificationSeverity.Error, RetryAsync);
        }
        catch (Exception error)
        {
            string failureTitle = pending?.Steam is null ? "未能保存OP视频" : "无法下载 Steam OP视频";
            string message = $"{failureTitle} · {title}。{error.Message}";
            if (pending is null)
                Notify(message, NotificationSeverity.Error, rule: NotificationPriority.OpeningVideoSaveFailed);
            else
                NotifyDownloadFailure(NotificationPriority.OpeningVideoDownloadFailed, gameId, RetryOpeningVideoLabel, message, NotificationSeverity.Error, RetryAsync);
        }
        finally
        {
            try
            {
                if (cancelRequestCleanup is not null)
                    await cancelRequestCleanup;
                if (staging is { } directory
                    && (!_shutdown.IsCancellationRequested || userCancellation.IsCancellationRequested || _removingGameIds.Contains(gameId)))
                {
                    await Task.Run(() =>
                    {
                        File.Delete(Path.Combine(directory, OpeningVideoRequestFile));
                        Directory.Delete(directory, recursive: true);
                    });
                }
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Cannot clean up OP download: {0}", error.Message);
            }
            finally
            {
                lease?.Dispose();
                _openingDownloads.Remove(gameId);
                if (admitted)
                    _videoDownloads.Release();
            }
        }

        return;

        Task RetryAsync() => RunOpeningVideoDownloadAsync(gameId, title, pending);
    }

    private Task<string> DownloadSteamTrailerAsync(SteamStoreClient.SteamTrailer? trailer, string directory,
        BackgroundActivity activity, CancellationToken token)
    {
        if (trailer?.Address is not { IsAbsoluteUri: true, Scheme: "https" or "http", UserInfo.Length: 0 }
            || trailer.Extension is not (".mp4" or ".webm" or ".ts"))
            throw new InvalidDataException("Steam OP视频下载记录无效。");

        int segmentConcurrency = HlsSegmentConcurrency;
        var progress = new Progress<double>(value => activity.ReportProgress((int)Math.Round(value * 100)));
        return Task.Run(async () =>
        {
            string path = Path.Combine(directory, "opening" + trailer.Extension);
            if (File.Exists(path))
                return path;

            if (trailer.IsStream)
            {
                string recording = Path.Combine(directory, "recording.ts");
                File.Delete(recording);
                await Views.OpeningVideoRecorder.RecordAsync(trailer.Address, recording, progress, token,
                    segmentConcurrency);
                File.Move(recording, path);
            }
            else
                await _steamStore.DownloadAsync(trailer.Address, path, token);
            return path;
        }, token);
    }

    private async Task<string> DownloadOpeningVideoAsync(OpeningVideo video, string stagingDirectory,
        BackgroundActivity activity, CancellationTokenSource cancellation)
    {
        string ytDlp = await EnsureYtDlpAsync(cancellation);
        string? ffmpeg = _openingVideos.FindFfmpeg();
        if (ffmpeg is null && video.NeedsFfmpeg)
            ffmpeg = await EnsureVideoToolAsync("FFmpeg", _openingVideos.FindFfmpeg, _openingVideos.InstallFfmpegAsync, cancellation);

        var progress = ObserveVideoProgress(activity);
        var token = cancellation.Token;
        int concurrentFragments = YtDlpConcurrentFragments;
        return await Task.Run(() => OpeningVideos.DownloadAsync(ytDlp, ffmpeg, video, stagingDirectory, progress,
            token, concurrentFragments), token);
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
            using var activity = BeginBackgroundActivity(title, cancellation: cancellation,
                priority: ActivityPriority.InstallVideoTool);
            var progress = new Progress<int?>(activity.ReportProgress);
            string path = await RunBackgroundAsync(ActivityPriority.InstallVideoTool, title, token => install(progress, token),
                cancellation, showActivity: false);
            Notify($"{name} 已安装。", NotificationSeverity.Information, rule: NotificationPriority.VideoToolInstalled);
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

public sealed record HomeVideoEndOption(string Id, string Label);

public sealed record VideoDecodeOption(string Id, string Label);

internal sealed record PendingOpeningVideo(OpeningVideo? Video = null, SteamStoreClient.SteamTrailer? Steam = null);

[JsonSerializable(typeof(PendingOpeningVideo))]
internal sealed partial class OpeningVideoDownloadJsonContext : JsonSerializerContext;
