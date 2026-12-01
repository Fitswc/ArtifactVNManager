using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;

namespace GalManager.Views;

public sealed class RemoteArtworkThumbnail : Image
{
    public static readonly StyledProperty<Func<CancellationTokenSource, Task<byte[]>>?> LoaderProperty =
        AvaloniaProperty.Register<RemoteArtworkThumbnail, Func<CancellationTokenSource, Task<byte[]>>?>(nameof(Loader));

    public static readonly DirectProperty<RemoteArtworkThumbnail, bool> HasFailedProperty =
        AvaloniaProperty.RegisterDirect<RemoteArtworkThumbnail, bool>(nameof(HasFailed), control => control.HasFailed);

    private CancellationTokenSource? _request;
    private bool _inViewport;
    private bool _hasFailed;

    public Func<CancellationTokenSource, Task<byte[]>>? Loader
    {
        get => GetValue(LoaderProperty);
        set => SetValue(LoaderProperty, value);
    }

    public int DecodeWidth { get; set; }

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
        if (change.Property != LoaderProperty)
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
        if (Loader is not { } load || Source is not null || _request is not null || HasFailed)
            return;

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var bytes = await load(request);
            int width = DecodeWidth;
            var image = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return width > 0 ? Bitmap.DecodeToWidth(stream, width) : new Bitmap(stream);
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
