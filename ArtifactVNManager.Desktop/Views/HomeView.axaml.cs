using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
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
    private Task _playbackWork = Task.CompletedTask;
    private WriteableBitmap? _frame;
    private bool _paused;
    private bool _repeatPending;
    private CancellationTokenSource? _openingVideoStart;
    private MainViewModel? _viewModel;

    public string? OpeningVideoPath
    {
        get => GetValue(OpeningVideoPathProperty);
        set => SetValue(OpeningVideoPathProperty, value);
    }

    public HomeView()
    {
        InitializeComponent();
        this.Bind(OpeningVideoPathProperty, CompiledBinding.Create<MainViewModel, string?>(model => model.HomeOpeningVideoPath));
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded)
                AttachViewModel(DataContext as MainViewModel);
        };
        _frameTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(1000d / 30), DispatcherPriority.Render, RenderFrame);
        _frameTimer.Stop();
    }

    // Removing a game renames its folder, and Windows refuses that while the OP file is still open.
    private void AttachViewModel(MainViewModel? model)
    {
        if (_viewModel is not null)
            _viewModel.HomePlaybackStopRequested -= OnPlaybackStopRequested;

        _viewModel = model;
        if (_viewModel is not null)
            _viewModel.HomePlaybackStopRequested += OnPlaybackStopRequested;
    }

    private Task OnPlaybackStopRequested()
    {
        StopPlayback();
        return _playbackWork;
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
        if (!IsLoaded || !this.IsAttachedToVisualTree() || !IsVisible || autoplay && OpeningVideoPath is null)
            return;

        var request = new CancellationTokenSource();
        _openingVideoStart = request;
        _playbackWork = StartOpeningVideoAsync(_playbackWork, request, autoplay);
    }

    // Flipping through covers used to build a LibVLC player per click; only the selection that
    // survives the debounce window is allowed to start playback.
    private async Task StartOpeningVideoAsync(Task previous, CancellationTokenSource request, bool autoplay)
    {
        HomeVideoPlayback? starting = null;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainViewModel? viewModel = null;
        string? path = null;
        var token = request.Token;
        try
        {
            // A superseded native startup still owns its player until it returns and is disposed.
            await previous;
            token.ThrowIfCancellationRequested();
            if (autoplay)
                await Task.Delay(300, token);
            if (DataContext is not MainViewModel { IsHomeShowcase: true } model
                || _playback is not null || !IsLoaded || !IsEffectivelyVisible)
                return;

            viewModel = model;
            path = autoplay ? OpeningVideoPath : model.HomeVideoPath;
            if (path is null)
                return;

            bool muted = model.IsHomeVideoMuted;
            VideoLoadingOverlay.IsVisible = true;
            starting = await Task.Run(() => CreatePlayback(path, muted, ready.Task, token), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(DataContext, model) || !model.IsHomeShowcase || !IsLoaded || !IsEffectivelyVisible)
                return;

            _playback = starting;
            starting = null;
            SetPlaybackAction("暂停", showPauseIcon: true);
            UpdateMuteButton(muted);
            _frameTimer.Start();
            ready.SetResult(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (!token.IsCancellationRequested
                                      && error is (FileNotFoundException or DirectoryNotFoundException)
                                      && path is not null && path == viewModel?.HomeOpeningVideoPath)
        {
            viewModel.ReportMissingHomeOpeningVideo(path);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                Trace.TraceError(error.ToString());
                viewModel?.Notify($"无法播放主页视频。{error.Message}");
            }
        }
        finally
        {
            ready.TrySetResult(false);
            if (ReferenceEquals(_openingVideoStart, request))
            {
                _openingVideoStart = null;
                if (_playback is null)
                    VideoLoadingOverlay.IsVisible = false;
            }
            // A player whose start lost the race never became the active playback; release it here.
            if (starting is { } orphan)
                await Task.Run(() => DisposePlayback(orphan));
            request.Dispose();
        }
    }

    private void CancelOpeningVideoStart()
    {
        var request = _openingVideoStart;
        _openingVideoStart = null;
        request?.Cancel();
    }

    private HomeVideoPlayback CreatePlayback(string path, bool muted, Task<bool> ready, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _ = File.GetAttributes(path);
        var playback = new HomeVideoPlayback(muted);
        try
        {
            token.ThrowIfCancellationRequested();
            playback.Finished += (_, _) => _ = DispatchPlaybackEventAsync(ready, () => OnVideoFinished(playback));
            playback.Failed += (_, _) => _ = DispatchPlaybackEventAsync(ready, () => FailPlayback(playback, "无法播放这个视频，请检查文件。"));
            if (!playback.Play(path))
                throw new InvalidOperationException("播放器无法打开所选视频。");
            return playback;
        }
        catch
        {
            DisposePlayback(playback);
            throw;
        }
    }

    private static async Task DispatchPlaybackEventAsync(Task<bool> ready, Action action)
    {
        if (await ready.ConfigureAwait(false))
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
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
        if (DataContext is MainViewModel { IsReady: true, SelectedGame: { } card } && TopLevel.GetTopLevel(this) is MainWindow window)
        {
            StopPlayback();
            await window.OpenFeaturedDetailsAsync(card);
        }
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

        if (OpeningVideoPath is { } path && _viewModel?.CheckHomeOpeningVideo(path) == true)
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
        if (VideoLoadingOverlay is { } overlay)
            overlay.IsVisible = false;

        var playback = _playback;
        if (playback is null)
            return;

        _playback = null;
        _frameTimer.Stop();
        _playbackWork = ReleasePlaybackAsync(_playbackWork, playback);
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

    private static async Task ReleasePlaybackAsync(Task previous, HomeVideoPlayback playback)
    {
        await previous.ConfigureAwait(false);
        await Task.Run(() => DisposePlayback(playback)).ConfigureAwait(false);
    }

    private static void DisposePlayback(HomeVideoPlayback playback)
    {
        try
        {
            playback.Dispose();
        }
        catch (Exception error)
        {
            Trace.TraceError($"Could not release the home video player: {error}");
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OpeningVideoPathProperty)
        {
            StopPlayback();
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
        AttachViewModel(DataContext as MainViewModel);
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
        AttachViewModel(null);
        StopPlayback();
        base.OnDetachedFromVisualTree(e);
    }
}
