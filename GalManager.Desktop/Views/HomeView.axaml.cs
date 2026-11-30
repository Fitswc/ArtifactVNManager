using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class HomeView : UserControl
{
    private static readonly FilePickerFileType MediaFiles = new("视频或图片")
    {
        Patterns = ["*.mp4", "*.m4v", "*.webm", "*.mkv", "*.mov", "*.avi",
            "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"]
    };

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

    private async void ChooseMedia(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel viewModel || TopLevel.GetTopLevel(this) is not { } top)
            return;

        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择主页媒体",
                FileTypeFilter = [MediaFiles]
            });
            if (files.Count == 0)
                return;

            var path = files[0].TryGetLocalPath();
            if (path is null)
                throw new IOException("请选择本地媒体文件。");

            StopPlayback();
            await viewModel.SetHomeMediaAsync(path);
        }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            viewModel.Error = $"无法选择主页媒体。{error.Message}";
        }
    }

    private async void ResetMedia(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainViewModel viewModel)
        {
            StopPlayback();
            await viewModel.SetHomeMediaAsync(null);
        }
    }

    private void PlayVideo(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel { HomeVideoPath: { } path } viewModel || _playback is not null)
            return;

        try
        {
            viewModel.Error = null;
            if (!File.Exists(path))
                throw new FileNotFoundException("原视频文件已移动或删除。");

            var playback = new HomeVideoPlayback();
            _playback = playback;
            playback.Finished += (_, _) => Dispatcher.UIThread.Post(() => EndPlayback(playback, null));
            playback.Failed += (_, _) => Dispatcher.UIThread.Post(() =>
                EndPlayback(playback, "无法播放这个视频，请检查文件或选择其他媒体。"));
            if (!playback.Play(path))
                throw new InvalidOperationException("播放器无法打开所选视频。");

            PlayVideoButton.IsEnabled = false;
            PauseVideoButton.IsVisible = true;
            StopVideoButton.IsVisible = true;
            _frameTimer.Start();
        }
        catch (Exception error)
        {
            StopPlayback();
            Trace.TraceError(error.ToString());
            viewModel.Error = $"无法播放主页视频。{error.Message}";
        }
    }

    private void PauseVideo(object? sender, RoutedEventArgs args)
    {
        if (_playback is not { } playback)
            return;

        _paused = !_paused;
        playback.SetPaused(_paused);
        PauseVideoButton.Content = _paused ? "继续" : "暂停";
        if (_paused)
            _frameTimer.Stop();
        else
            _frameTimer.Start();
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
        VideoSurface.IsVisible = true;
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
        VideoSurface.IsVisible = false;
        Poster.IsVisible = true;
        _frame?.Dispose();
        _frame = null;
        _paused = false;
        PlayVideoButton.IsEnabled = true;
        PauseVideoButton.Content = "暂停";
        PauseVideoButton.IsVisible = false;
        StopVideoButton.IsVisible = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && !IsVisible)
            StopPlayback();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopPlayback();
        base.OnDetachedFromVisualTree(e);
    }
}
