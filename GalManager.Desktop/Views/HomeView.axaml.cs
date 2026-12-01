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
            viewModel.Notify($"无法播放主页视频。{error.Message}");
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

    private void ChangeFeaturedGame(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, FeaturedCovers))
            StopPlayback();
    }

    private async void OpenFeaturedDetails(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { SelectedGame: { } card } && TopLevel.GetTopLevel(this) is MainWindow window)
            await window.OpenFeaturedDetailsAsync(card);
    }

    private void EndPlayback(HomeVideoPlayback playback, string? error)
    {
        if (!ReferenceEquals(_playback, playback))
            return;

        StopPlayback();
        if (error is not null && DataContext is MainViewModel viewModel)
            viewModel.Notify(error);
    }

    private void RenderFrame(object? sender, EventArgs args)
    {
        if (_playback?.TryCopyFrame(ref _frame) != true)
            return;

        VideoSurface.Source = _frame;
        VideoBackdrop.IsVisible = true;
        VideoSurface.InvalidateVisual();
        Poster.IsVisible = false;
        Classes.Set("videoPlaying", true);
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
        Classes.Set("videoPlaying", false);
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
        bool compact = e.NewSize.Width < 850 || e.NewSize.Height < 590;
        Classes.Set("compact", compact);
        FeatureMedia.MinHeight = compact ? Math.Clamp(e.NewSize.Height * 0.60, 265, 380)
            : Math.Clamp(e.NewSize.Height * 0.49, 360, 520);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopPlayback();
        base.OnDetachedFromVisualTree(e);
    }
}
