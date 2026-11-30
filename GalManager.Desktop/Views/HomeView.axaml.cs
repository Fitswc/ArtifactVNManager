using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class HomeView : UserControl
{
    private const double CoverPreviewSpace = 88;

    private readonly DispatcherTimer _frameTimer;
    private HomeVideoPlayback? _playback;
    private WriteableBitmap? _frame;
    private bool _paused;

    public HomeView()
    {
        InitializeComponent();
        _frameTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(1000d / 30), DispatcherPriority.Render, RenderFrame);
        _frameTimer.Stop();
    }

    private void ToggleVideoPlayback(object? sender, RoutedEventArgs args)
    {
        if (_playback is { } playback)
            TogglePause(playback);
        else
            PlayVideo();
    }

    private void PlayVideo()
    {
        if (DataContext is not MainViewModel { HomeVideoPath: { } path } viewModel)
            return;

        try
        {
            viewModel.Error = null;
            if (!File.Exists(path))
                throw new FileNotFoundException("原视频文件已移动或删除。");

            var playback = new HomeVideoPlayback();
            _playback = playback;
            playback.Finished += (_, _) => Dispatcher.UIThread.Post(() => EndPlayback(playback, null));
            playback.Failed += (_, _) => Dispatcher.UIThread.Post(() => EndPlayback(playback, "无法播放这个视频，请检查文件。"));
            if (!playback.Play(path))
                throw new InvalidOperationException("播放器无法打开所选视频。");

            SetPlaybackAction("暂停", showPauseIcon: true);
            _frameTimer.Start();
        }
        catch (Exception error)
        {
            StopPlayback();
            Trace.TraceError(error.ToString());
            viewModel.Error = $"无法播放主页视频。{error.Message}";
        }
    }

    private void TogglePause(HomeVideoPlayback playback)
    {
        _paused = !_paused;
        playback.SetPaused(_paused);
        SetPlaybackAction(_paused ? "继续" : "暂停", showPauseIcon: !_paused);
        if (_paused)
            _frameTimer.Stop();
        else
            _frameTimer.Start();
    }

    private void SetPlaybackAction(string label, bool showPauseIcon)
    {
        PlayVideoIcon.IsVisible = !showPauseIcon;
        PauseVideoIcon.IsVisible = showPauseIcon;
        ToolTip.SetTip(VideoPlaybackButton, label);
        AutomationProperties.SetName(VideoPlaybackButton, label);
    }

    private void StopVideo(object? sender, RoutedEventArgs args) => StopPlayback();

    private void EndPlayback(HomeVideoPlayback playback, string? error)
    {
        if (!ReferenceEquals(_playback, playback))
            return;

        StopPlayback();
        if (error is not null && DataContext is MainViewModel viewModel)
            viewModel.Error = error;
    }

    private void RenderFrame(object? sender, EventArgs args)
    {
        if (_playback?.TryCopyFrame(ref _frame) != true)
            return;

        VideoSurface.Source = _frame;
        VideoBackdrop.IsVisible = true;
        VideoSurface.InvalidateVisual();
        Poster.IsVisible = false;
    }

    private void StopPlayback()
    {
        var playback = _playback;
        if (playback is null)
            return;

        _playback = null;
        _frameTimer.Stop();
        playback.Dispose();
        VideoSurface.Source = null;
        VideoBackdrop.IsVisible = false;
        Poster.IsVisible = true;
        _frame?.Dispose();
        _frame = null;
        _paused = false;
        SetPlaybackAction("播放视频", showPauseIcon: false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && !IsVisible)
            StopPlayback();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Classes.Set("compact", e.NewSize.Width < 680 || e.NewSize.Height < 480);
        FeatureMedia.MaxHeight = Math.Max(0, e.NewSize.Height - CoverPreviewSpace);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopPlayback();
        base.OnDetachedFromVisualTree(e);
    }
}
