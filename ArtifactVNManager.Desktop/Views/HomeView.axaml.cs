using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class HomeView : UserControl
{
    public static readonly StyledProperty<string?> OpeningVideoPathProperty = AvaloniaProperty.Register<HomeView, string?>(nameof(OpeningVideoPath));

    private readonly DispatcherTimer _frameTimer;
    private HomeVideoPlayback? _playback;
    private Task _playbackCleanup = Task.CompletedTask;
    private WriteableBitmap? _frame;
    private bool _paused;
    private bool _repeatPending;
    private CancellationTokenSource? _openingVideoStart;
    private MainViewModel? _viewModel;
    private FileSystemWatcher? _openingVideoWatcher;

    public string? OpeningVideoPath
    {
        get => GetValue(OpeningVideoPathProperty);
        set => SetValue(OpeningVideoPathProperty, value);
    }

    public HomeView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        _frameTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(1000d / 30), DispatcherPriority.Render, RenderFrame);
        _frameTimer.Stop();
    }

    // Removing a game renames its folder, and Windows refuses that while the OP file is still open.
    private void AttachViewModel()
    {
        if (_viewModel is not null)
            _viewModel.HomePlaybackStopRequested -= OnPlaybackStopRequested;

        _viewModel = DataContext as MainViewModel;
        if (_viewModel is not null)
            _viewModel.HomePlaybackStopRequested += OnPlaybackStopRequested;
    }

    private void OnPlaybackStopRequested(object? sender, EventArgs e)
    {
        // The removal runs right after this returns, so stop synchronously when already on the UI
        // thread; posting would let the directory rename race the file handle release.
        if (Dispatcher.UIThread.CheckAccess())
            StopPlayback();
        else
            Dispatcher.UIThread.Post(StopPlayback);
    }

    // Launching hands the machine to the game, so stop the showcase audio competing with it.
    private void MuteFeaturedVideo(object? sender, RoutedEventArgs args)
    {
        _playback?.SetMuted(true);
        if (DataContext is MainViewModel viewModel)
            viewModel.IsHomeVideoMuted = true;
        UpdateMuteButton(true);
    }

    private void ToggleVideoPlayback(object? sender, RoutedEventArgs args)
    {
        if (_playback is { } playback)
            TogglePause(playback);
        else if (DataContext is MainViewModel { HomeVideoPath: not null })
            QueueOpeningVideo(autoplay: false);
    }

    private void QueueOpeningVideo(bool autoplay = true)
    {
        CancelOpeningVideoStart();
        if (!IsLoaded || !IsVisible || autoplay && OpeningVideoPath is null)
            return;

        var request = new CancellationTokenSource();
        _openingVideoStart = request;
        _ = StartOpeningVideoAsync(request, autoplay);
    }

    // Flipping through covers used to build a LibVLC player per click; only the selection that
    // survives the debounce window is allowed to start playback.
    private async Task StartOpeningVideoAsync(CancellationTokenSource request, bool autoplay)
    {
        try
        {
            if (autoplay)
                // Long enough for the navigation rail's selection motion to finish before LibVLC
                // takes the UI thread; building the player mid-motion chops the trail in half.
                await Task.Delay(300, request.Token);
            await _playbackCleanup.WaitAsync(request.Token);
            if (request.IsCancellationRequested || _playback is not null || !IsLoaded || !IsEffectivelyVisible)
                return;
            if (DataContext is not MainViewModel viewModel)
                return;

            if ((autoplay ? OpeningVideoPath : viewModel.HomeVideoPath) is { } path)
                PlayVideo(path, viewModel);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_openingVideoStart, request))
                _openingVideoStart = null;
            request.Dispose();
        }
    }

    private void CancelOpeningVideoStart()
    {
        var request = _openingVideoStart;
        _openingVideoStart = null;
        request?.Cancel();
    }

    private void UpdateOpeningVideoWatcher()
    {
        StopOpeningVideoWatcher();
        if (!IsLoaded || OpeningVideoPath is not { } path)
            return;

        try
        {
            var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.FileName
            };
            _openingVideoWatcher = watcher;
            watcher.Deleted += (_, _) => QueueCheck();
            watcher.Renamed += (_, _) => QueueCheck();
            watcher.Error += (_, _) => QueueCheck();
            watcher.EnableRaisingEvents = true;

            void QueueCheck() => Dispatcher.UIThread.Post(() =>
            {
                // 旧监听器排入的回调可能晚到，只检查当前监听器对应的文件。
                if (ReferenceEquals(_openingVideoWatcher, watcher))
                    CheckOpeningVideo(path);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            StopOpeningVideoWatcher();
            Trace.TraceWarning($"无法监视 OP 视频文件：{error.Message}");
        }

        // Catch deletions between resolving the path and starting the watcher.
        Dispatcher.UIThread.Post(() => CheckOpeningVideo(path));
    }

    private void StopOpeningVideoWatcher()
    {
        var watcher = _openingVideoWatcher;
        _openingVideoWatcher = null;
        watcher?.Dispose();
    }

    private bool CheckOpeningVideo(string path)
    {
        if (!this.IsAttachedToVisualTree() || OpeningVideoPath != path || DataContext is not MainViewModel viewModel)
            return false;

        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            viewModel.ReportMissingHomeOpeningVideo(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"无法检查 OP 视频文件：{error.Message}");
            return false;
        }
    }

    private void PlayVideo(string path, MainViewModel viewModel)
    {
        try
        {
            _ = File.GetAttributes(path);

            var playback = new HomeVideoPlayback(viewModel.IsHomeVideoMuted);
            _playback = playback;
            playback.Finished += (_, _) => Dispatcher.UIThread.Post(() => OnVideoFinished(playback));
            playback.Failed += (_, _) => Dispatcher.UIThread.Post(() => FailPlayback(playback, "无法播放这个视频，请检查文件。"));
            VideoLoadingOverlay.IsVisible = true;
            if (!playback.Play(path))
                throw new InvalidOperationException("播放器无法打开所选视频。");

            SetPlaybackAction("暂停", showPauseIcon: true);
            UpdateMuteButton(viewModel.IsHomeVideoMuted);
            _frameTimer.Start();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException
                                      && path == viewModel.HomeOpeningVideoPath)
        {
            viewModel.ReportMissingHomeOpeningVideo(path);
        }
        catch (Exception error)
        {
            StopPlayback();
            Trace.TraceError(error.ToString());
            viewModel.Notify($"无法播放主页视频。{error.Message}");
        }
    }

    private void TogglePause(HomeVideoPlayback playback)
    {
        _paused = !_paused;
        if (_repeatPending)
        {
            if (!RestartVideo(playback))
                return;
        }
        else
        {
            playback.SetPaused(_paused);
        }

        SetPlaybackAction(_paused ? "继续" : "暂停", showPauseIcon: !_paused);
        if (_paused)
            _frameTimer.Stop();
        else
            _frameTimer.Start();
    }

    private void ToggleVideoMute(object? sender, RoutedEventArgs args)
    {
        if (_playback is not { } playback || DataContext is not MainViewModel viewModel)
            return;

        bool muted = !viewModel.IsHomeVideoMuted;
        playback.SetMuted(muted);
        viewModel.IsHomeVideoMuted = muted;
        UpdateMuteButton(muted);
    }

    private void UpdateMuteButton(bool muted)
    {
        string label = muted ? "取消静音" : "静音";
        VideoMutedIcon.IsVisible = muted;
        VideoSoundIcon.IsVisible = !muted;
        ToolTip.SetTip(VideoMuteButton, label);
        AutomationProperties.SetName(VideoMuteButton, label);
    }

    private void SetPlaybackAction(string label, bool showPauseIcon)
    {
        PlayVideoIcon.IsVisible = !showPauseIcon;
        PauseVideoIcon.IsVisible = showPauseIcon;
        ToolTip.SetTip(VideoPlaybackButton, label);
        AutomationProperties.SetName(VideoPlaybackButton, label);
    }

    private void StopVideo(object? sender, RoutedEventArgs args) => StopPlayback();

    private void ChangeFeaturedGame(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, FeaturedCovers))
            return;

        StopPlayback();
        // StopPlayback cancels any pending start, and this handler may run after the new path was
        // already queued, so re-arm the debounce. The path is read when the timer expires.
        QueueOpeningVideo();
    }

    private async void OpenFeaturedDetails(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { SelectedGame: { } card } && TopLevel.GetTopLevel(this) is MainWindow window)
            await window.OpenFeaturedDetailsAsync(card);
    }

    private void OnVideoFinished(HomeVideoPlayback playback)
    {
        if (!ReferenceEquals(_playback, playback))
            return;

        if (!playback.HasDisplayedFrame)
        {
            StopPlayback();
            return;
        }

        if (_paused)
            _repeatPending = true;
        else
            RestartVideo(playback);
    }

    private bool RestartVideo(HomeVideoPlayback playback)
    {
        _repeatPending = false;
        if (playback.Restart())
            return true;

        FailPlayback(playback, "无法重新播放主页视频。");
        return false;
    }

    private void FailPlayback(HomeVideoPlayback playback, string error)
    {
        if (!ReferenceEquals(_playback, playback))
            return;

        if (OpeningVideoPath is { } path && CheckOpeningVideo(path))
            return;

        StopPlayback();
        if (DataContext is MainViewModel viewModel)
            viewModel.Notify(error);
    }

    private void RenderFrame(object? sender, EventArgs args)
    {
        if (_playback?.TryCopyFrame(ref _frame) != true)
            return;

        VideoSurface.Source = _frame;
        VideoSurface.InvalidateVisual();
        if (VideoBackdrop.IsVisible)
            return;

        VideoLoadingOverlay.IsVisible = false;
        VideoBackdrop.IsVisible = true;
        VideoMuteButton.IsEnabled = true;
        Poster.IsVisible = false;
        Classes.Set("videoPlaying", true);
    }

    private void StopPlayback()
    {
        // Also cancels a start that is still inside the debounce window.
        CancelOpeningVideoStart();

        var playback = _playback;
        if (playback is null)
            return;

        _playback = null;
        _frameTimer.Stop();
        // LibVLC waits for its decoder threads in Stop. Only this task owns the detached player.
        _playbackCleanup = Task.Run(() =>
        {
            try
            {
                playback.Dispose();
            }
            catch (Exception error)
            {
                Trace.TraceError($"Could not release the home video player: {error}");
            }
        });
        VideoLoadingOverlay.IsVisible = false;
        VideoSurface.Source = null;
        VideoBackdrop.IsVisible = false;
        Poster.IsVisible = true;
        Classes.Set("videoPlaying", false);
        _frame?.Dispose();
        _frame = null;
        _paused = false;
        _repeatPending = false;
        VideoMuteButton.IsEnabled = false;
        SetPlaybackAction("播放视频", showPauseIcon: false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OpeningVideoPathProperty)
        {
            StopPlayback();
            UpdateOpeningVideoWatcher();
            QueueOpeningVideo();
        }
        else if (change.Property == IsVisibleProperty)
        {
            if (IsVisible)
                QueueOpeningVideo();
            else
                StopPlayback();
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        UpdateOpeningVideoWatcher();
        QueueOpeningVideo();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        bool compact = e.NewSize.Width < 850 || e.NewSize.Height < 590;
        Classes.Set("compact", compact);
        FeatureMedia.MinHeight = compact ? Math.Clamp(e.NewSize.Height * 0.60, 265, 380)
            : Math.Clamp(e.NewSize.Height * 0.49, 360, 520);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopOpeningVideoWatcher();
        StopPlayback();
        base.OnDetachedFromVisualTree(e);
    }
}
