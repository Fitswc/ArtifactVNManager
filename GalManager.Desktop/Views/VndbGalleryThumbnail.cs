using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using GalManager.ViewModels;

namespace GalManager.Views;

public sealed class VndbGalleryThumbnail : Image
{
    public static readonly StyledProperty<VndbArtworkTile?> TileProperty = AvaloniaProperty.Register<VndbGalleryThumbnail, VndbArtworkTile?>(nameof(Tile));

    public static readonly DirectProperty<VndbGalleryThumbnail, bool> HasFailedProperty =
        AvaloniaProperty.RegisterDirect<VndbGalleryThumbnail, bool>(nameof(HasFailed), control => control.HasFailed);

    private CancellationTokenSource? _request;
    private bool _inViewport;
    private bool _hasFailed;

    public VndbArtworkTile? Tile
    {
        get => GetValue(TileProperty);
        set => SetValue(TileProperty, value);
    }

    public bool HasFailed
    {
        get => _hasFailed;
        private set => SetAndRaise(HasFailedProperty, ref _hasFailed, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EffectiveViewportChanged += UpdateViewport;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EffectiveViewportChanged -= UpdateViewport;
        _inViewport = false;
        ResetPreview();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TileProperty)
            return;

        ResetPreview();
        if (_inViewport)
            _ = LoadAsync();
    }

    private void UpdateViewport(object? sender, EffectiveViewportChangedEventArgs e)
    {
        bool visible = new Rect(Bounds.Size).Intersects(e.EffectiveViewport);
        if (_inViewport == visible)
            return;

        _inViewport = visible;
        if (visible)
            _ = LoadAsync();
        else
            CancelRequest();
    }

    private async Task LoadAsync()
    {
        if (Tile is not { } tile || Source is not null || _request is not null || HasFailed)
            return;

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var bytes = await tile.DownloadAsync(request);
            var image = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return new Bitmap(stream);
            }, request.Token);
            if (_request == request)
                Source = image;
            else
                image.Dispose();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
                                          or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (_request == request)
                HasFailed = true;
        }
        finally
        {
            if (_request == request)
                _request = null;
        }
    }

    private void ResetPreview()
    {
        CancelRequest();
        var image = Source as Bitmap;
        Source = null;
        image?.Dispose();
        HasFailed = false;
    }

    private void CancelRequest()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }
}
