using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class HomeView : UserControl
{
    public static readonly StyledProperty<string?> OpeningVideoPathProperty = AvaloniaProperty.Register<HomeView, string?>(nameof(OpeningVideoPath));

    private bool _frameLoop;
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
        FeatureMedia.RenderTransform = _featureSlide;
        // Tunnel so the outgoing slide starts before the list box changes the selection.
        FeaturedCovers.AddHandler(PointerPressedEvent, PressFeaturedCover, RoutingStrategies.Tunnel);
        this.Bind(OpeningVideoPathProperty, CompiledBinding.Create<MainViewModel, string?>(model => model.HomeOpeningVideoPath));
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded)
                AttachViewModel(DataContext as MainViewModel);
        };
    }

    // Removing a game renames its folder, and Windows refuses that while the OP file is still open.
    private void AttachViewModel(MainViewModel? model)
    {
        if (_viewModel is not null)
        {
            _viewModel.HomePlaybackStopRequested -= OnPlaybackStopRequested;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = model;
        if (_viewModel is not null)
        {
            _viewModel.HomePlaybackStopRequested += OnPlaybackStopRequested;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        // 两款都没有 OP 的游戏之间切换时 OpeningVideoPath 不变（都是 null），只能靠选中项判断。
        if (args.PropertyName is nameof(MainViewModel.SelectedGame) or nameof(MainViewModel.HomeVideoEndBehavior))
            UpdateIdleRotation();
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
        // Wait for the start only where callers need a settled handle; the start itself no longer
        // waits for the previous player to finish disposing.
        _playbackWork = Task.WhenAll(_playbackWork, StartOpeningVideoAsync(request, autoplay));
    }

    // Flipping through covers used to build a LibVLC player per click; only the selection that
    // survives the debounce window is allowed to start playback.
    private async Task StartOpeningVideoAsync(CancellationTokenSource request, bool autoplay)
    {
        HomeVideoPlayback? starting = null;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainViewModel? viewModel = null;
        string? path = null;
        var token = request.Token;
        try
        {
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
            starting = await Task.Run(() => CreatePlayback(path, muted, model.VideoDecodeMode, ready.Task, token), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(DataContext, model) || !model.IsHomeShowcase || !IsLoaded || !IsEffectivelyVisible)
                return;

            _playback = starting;
            starting = null;
            SetPlaybackAction("暂停", showPauseIcon: true);
            UpdateMuteButton(muted);
            StartFrameLoop();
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

    private HomeVideoPlayback CreatePlayback(string path, bool muted, string decodeMode,
        Task<bool> ready, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _ = File.GetAttributes(path);
        var playback = new HomeVideoPlayback(muted, decodeMode);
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
            StopFrameLoop();
        else
            StartFrameLoop();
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

    private static readonly TimeSpan FeaturedSlideDuration = TimeSpan.FromMilliseconds(220);

    private static readonly Transitions FeaturedSlideMotion = new()
    {
        new DoubleTransition
        {
            Property = TranslateTransform.XProperty,
            Duration = FeaturedSlideDuration,
            Easing = new CubicEaseOut()
        }
    };

    private CancellationTokenSource? _slideRequest;
    private bool _buttonSlideActive;
    private bool _coverPressBusy;
    private int _featuredIndex = -1;
    private object? _featuredSource;
    private readonly TranslateTransform _featureSlide = new();

    private async void StepFeaturedGame(object? sender, RoutedEventArgs e)
    {
        int step = ReferenceEquals(sender, PreviousGameButton) ? -1 : 1;
        await SlideFeaturedAsync(step);
    }

    private async void PressFeaturedCover(object? sender, PointerPressedEventArgs e)
    {
        if (_buttonSlideActive || _coverPressBusy || !e.GetCurrentPoint(FeaturedCovers).Properties.IsLeftButtonPressed)
            return;
        if ((e.Source as Control)?.DataContext is not GameCard card)
            return;

        int target = FeaturedCovers.Items.IndexOf(card);
        int current = FeaturedCovers.SelectedIndex;
        if (target < 0 || target == current)
            return;

        // The list box would change the selection on this same press; hold it until the outgoing
        // game has finished sliding out.
        e.Handled = true;
        _coverPressBusy = true;
        try
        {
            await SlideCoverExitAsync(target > current ? 1 : -1);
            FeaturedCovers.SelectedIndex = target;
        }
        finally
        {
            _coverPressBusy = false;
        }
    }

    // The outgoing game slides out on press; the selection change then swaps and slides in.
    private async Task SlideCoverExitAsync(int step)
    {
        double width = FeatureMedia.Bounds.Width;
        if (width <= 0 || !MainWindow.PageAnimationsEnabled())
            return;

        _slideRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _slideRequest = request;
        try
        {
            _featureSlide.Transitions = FeaturedSlideMotion;
            _featureSlide.X = -step * width;
            await Task.Delay(FeaturedSlideDuration, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_slideRequest, request))
            {
                _slideRequest = null;
                _featureSlide.Transitions = null;
                _featureSlide.X = 0;
            }
        }
    }

    private async Task SlideFeaturedAsync(int step)
    {
        if (DataContext is not MainViewModel { LibraryGames.Count: > 1 } model)
            return;

        StopPlayback();
        double width = FeatureMedia.Bounds.Width;
        if (width <= 0 || !MainWindow.PageAnimationsEnabled())
        {
            model.StepFeaturedGame(step);
            return;
        }

        // A second click interrupts the slide instead of being dropped.
        _slideRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _slideRequest = request;
        _buttonSlideActive = true;
        try
        {
            // The outgoing game leaves in the direction of travel; the incoming one enters from the
            // opposite edge of the clipped media frame.
            _featureSlide.Transitions = FeaturedSlideMotion;
            _featureSlide.X = -step * width;
            await Task.Delay(FeaturedSlideDuration, request.Token);
            model.StepFeaturedGame(step);
            _featureSlide.Transitions = null;
            _featureSlide.X = step * width;
            _featureSlide.Transitions = FeaturedSlideMotion;
            _featureSlide.X = 0;
            await Task.Delay(FeaturedSlideDuration, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_slideRequest, request))
            {
                _slideRequest = null;
                _buttonSlideActive = false;
                _featureSlide.Transitions = null;
                _featureSlide.X = 0;
            }
        }
    }

    // A cover click changes the selection before this runs, so the new game slides in from the
    // direction it came from.
    private async Task SlideCoverChangeAsync(int step)
    {
        double width = FeatureMedia.Bounds.Width;
        if (width <= 0 || !MainWindow.PageAnimationsEnabled())
            return;

        _slideRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _slideRequest = request;
        _buttonSlideActive = false;
        try
        {
            _featureSlide.Transitions = null;
            _featureSlide.X = step * width;
            _featureSlide.Transitions = FeaturedSlideMotion;
            _featureSlide.X = 0;
            await Task.Delay(FeaturedSlideDuration, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_slideRequest, request))
            {
                _slideRequest = null;
                _featureSlide.Transitions = null;
                _featureSlide.X = 0;
            }
        }
    }

    private void ChangeFeaturedGame(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, FeaturedCovers))
            return;

        StopPlayback();
        // StopPlayback cancels any pending start, and this handler may run after the new path was
        // already queued, so re-arm the debounce. The path is read when the timer expires.
        QueueOpeningVideo();

        int index = FeaturedCovers.SelectedIndex;
        // A rebuilt list resets the selection; the old index would pick a wrong slide direction.
        if (!ReferenceEquals(FeaturedCovers.ItemsSource, _featuredSource))
        {
            _featuredSource = FeaturedCovers.ItemsSource;
            _featuredIndex = index;
            return;
        }

        int previous = _featuredIndex;
        _featuredIndex = index;
        // Button slides and auto rotation animate themselves; this covers a direct cover click.
        if (!_buttonSlideActive && previous >= 0 && index >= 0 && index != previous)
            _ = SlideCoverChangeAsync(index > previous ? 1 : -1);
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
        {
            _repeatPending = true;
            return;
        }

        if (DataContext is not MainViewModel model)
        {
            StopPlayback();
            return;
        }

        switch (model.HomeVideoEndBehavior)
        {
            case "rotate" when model.LibraryGames.Count > 1:
                // MoveFeaturedGame wraps to the first game after the last one; reuse the button slide.
                _ = SlideFeaturedAsync(1);
                break;
            case "rotate":
                // A single game has nowhere to rotate to; keep showing its OP.
                RestartVideo(playback);
                break;
            case "banner":
                model.ShowBannerInsteadOfVideo();
                StopPlayback();
                break;
            default:
                RestartVideo(playback);
                break;
        }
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

    // 跟着合成器的刷新节拍取帧，不再用固定 30Hz 定时器（24fps 片源会和时间片打拍子，看起来掉帧）。
    private void StartFrameLoop()
    {
        if (_frameLoop)
            return;
        _frameLoop = true;
        ScheduleFrame();
    }

    private void ScheduleFrame()
    {
        if (!_frameLoop)
            return;
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            _frameLoop = false;
            return;
        }

        topLevel.RequestAnimationFrame(_ =>
        {
            if (!_frameLoop)
                return;
            RenderFrame();
            ScheduleFrame();
        });
    }

    private void StopFrameLoop() => _frameLoop = false;

    private void RenderFrame()
    {
        if (_playback?.TryCopyFrame(ref _frame) != true)
            return;

        if (!ReferenceEquals(VideoSurface.Source, _frame))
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

    // 主页切换游戏只替换 Media，播放器、音频输出与 vout 回调继续沿用。
    private bool TrySwitchPlayback(string path)
    {
        // 挂起的启动看到 _playback 非空会自行退出，不必等它。
        if (_playback is not { } playback
            || DataContext is not MainViewModel { IsHomeShowcase: true } model
            || playback.DecodeMode != model.VideoDecodeMode)
            return false;

        try
        {
            _ = File.GetAttributes(path);
            if (!playback.Play(path))
                return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.TraceWarning($"无法切换主页视频：{error.Message}");
            return false;
        }

        playback.SetMuted(model.IsHomeVideoMuted);
        UpdateMuteButton(model.IsHomeVideoMuted);
        _paused = false;
        _repeatPending = false;
        SetPlaybackAction("暂停", showPauseIcon: true);
        // 第一帧到达后 RenderFrame 会收起遮罩，这里先把上一段视频的画面让开。
        VideoLoadingOverlay.IsVisible = true;
        VideoBackdrop.IsVisible = false;
        StartFrameLoop();
        return true;
    }

    // 没有 OP 可播时，轮换模式靠定时器推进，否则主页会一直停在封面。
    private static readonly TimeSpan IdleRotationDelay = TimeSpan.FromSeconds(90);
    private CancellationTokenSource? _idleRotation;

    private void UpdateIdleRotation()
    {
        _idleRotation?.Cancel();
        _idleRotation?.Dispose();
        _idleRotation = null;

        if (DataContext is not MainViewModel { IsHomeShowcase: true, HomeVideoEndBehavior: "rotate" } model
            || !IsVisible || !IsLoaded || OpeningVideoPath is not null || model.LibraryGames.Count <= 1)
            return;

        var request = new CancellationTokenSource();
        _idleRotation = request;
        _ = RotateWhenIdleAsync(request);
    }

    private async Task RotateWhenIdleAsync(CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(IdleRotationDelay, request.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ReferenceEquals(_idleRotation, request))
            await SlideFeaturedAsync(1);
    }

    private void StopIdleRotation()
    {
        _idleRotation?.Cancel();
        _idleRotation?.Dispose();
        _idleRotation = null;
    }

    private void StopPlayback()
    {
        // Also cancels a start that is still inside the debounce window.
        StopIdleRotation();
        CancelOpeningVideoStart();
        if (VideoLoadingOverlay is { } overlay)
            overlay.IsVisible = false;

        var playback = _playback;
        if (playback is null)
            return;

        _playback = null;
        StopFrameLoop();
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
            // 只换片源时复用正在运行的播放器，省掉每次切换的播放器与音频输出重建。
            if (OpeningVideoPath is not { } path || !TrySwitchPlayback(path))
                StopPlayback();
            QueueOpeningVideo();
            UpdateIdleRotation();
        }
        else if (change.Property == IsVisibleProperty)
        {
            if (IsVisible)
            {
                QueueOpeningVideo();
                UpdateIdleRotation();
            }
            else
            {
                StopPlayback();
            }
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        AttachViewModel(DataContext as MainViewModel);
        QueueOpeningVideo();
        UpdateIdleRotation();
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
