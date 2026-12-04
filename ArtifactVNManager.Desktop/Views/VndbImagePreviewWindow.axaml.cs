using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

internal sealed record VndbPreviewImage(string Label, Uri? Thumbnail, Uri? Original);

public partial class VndbImagePreviewWindow : Window
{
    private readonly IReadOnlyList<VndbPreviewImage> _images = [];
    private readonly Func<Uri, CancellationToken, Task<byte[]>>? _downloadThumbnail;
    private readonly Func<Uri, CancellationToken, Task<byte[]>>? _downloadOriginal;
    private CancellationTokenSource? _request;
    private int _index;

    public VndbImagePreviewWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, NavigateWithKeyboard, RoutingStrategies.Tunnel);
    }

    internal VndbImagePreviewWindow(IReadOnlyList<VndbPreviewImage> images, int index,
        Func<Uri, CancellationToken, Task<byte[]>> downloadThumbnail,
        Func<Uri, CancellationToken, Task<byte[]>> downloadOriginal) : this()
    {
        _images = images;
        _index = index;
        _downloadThumbnail = downloadThumbnail;
        _downloadOriginal = downloadOriginal;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = ShowImageAsync(_index);
        CloseButton.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelLoad();
        ReplaceImage(null);
        base.OnClosed(e);
    }

    private void Previous(object? sender, RoutedEventArgs e) => _ = ShowImageAsync(_index - 1);

    private void Next(object? sender, RoutedEventArgs e) => _ = ShowImageAsync(_index + 1);

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();

    private void NavigateWithKeyboard(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (e.Key is not (Key.Left or Key.Right))
            return;

        e.Handled = true;
        _ = ShowImageAsync(_index + (e.Key == Key.Left ? -1 : 1));
    }

    private async Task ShowImageAsync(int index)
    {
        if (index < 0 || index >= _images.Count || _downloadOriginal is null || _downloadThumbnail is null)
            return;

        _index = index;
        CancelLoad();
        ReplaceImage(null);
        var entry = _images[index];
        ImageLabel.Text = entry.Label;
        ImagePosition.IsVisible = _images.Count > 1;
        ImagePosition.Text = $"{index + 1} / {_images.Count}";
        PreviousButton.IsVisible = NextButton.IsVisible = _images.Count > 1;
        PreviousButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index < _images.Count - 1;
        PreviewStatus.Text = "正在加载图片…";
        PreviewStatus.IsVisible = true;

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            await Task.Delay(60, request.Token);
            var bitmap = entry.Original is { } original
                ? await TryLoadAsync(original, _downloadOriginal, request.Token) : null;
            if (bitmap is null && entry.Thumbnail is { } thumbnail && thumbnail != entry.Original
                && !request.IsCancellationRequested)
                bitmap = await TryLoadAsync(thumbnail, _downloadThumbnail, request.Token);

            if (_request != request)
            {
                bitmap?.Dispose();
                return;
            }

            ReplaceImage(bitmap);
            PreviewStatus.IsVisible = bitmap is null;
            if (bitmap is null)
                PreviewStatus.Text = "图片暂不可用。";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_request == request)
                PreviewStatus.Text = "图片加载已取消。";
        }
        finally
        {
            if (_request == request)
                _request = null;
        }
    }

    private static async Task<Bitmap?> TryLoadAsync(Uri address, Func<Uri, CancellationToken, Task<byte[]>> download,
        CancellationToken token)
    {
        try
        {
            byte[] bytes = await download(address, token).ConfigureAwait(false);
            return await ScraperCover.DecodeAsync(bytes, width: 0, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or ArgumentException
                                          or InvalidOperationException or NotSupportedException || (error is OperationCanceledException
                                          && !token.IsCancellationRequested))
        {
            return null;
        }
    }

    private void CancelLoad()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }

    private void ReplaceImage(Bitmap? next)
    {
        var previous = FullImage.Source as Bitmap;
        FullImage.Source = next;
        previous?.Dispose();
    }
}
