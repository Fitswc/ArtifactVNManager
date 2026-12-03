using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ArtifactVNManager.Views;

public sealed class RemoteArtworkThumbnail : Image
{
    public static readonly StyledProperty<Func<int, CancellationTokenSource, Task<Bitmap?>>?> LoaderProperty =
        AvaloniaProperty.Register<RemoteArtworkThumbnail, Func<int, CancellationTokenSource, Task<Bitmap?>>?>(nameof(Loader));

    public static readonly DirectProperty<RemoteArtworkThumbnail, bool> HasFailedProperty =
        AvaloniaProperty.RegisterDirect<RemoteArtworkThumbnail, bool>(nameof(HasFailed), control => control.HasFailed);

    internal static readonly AttachedProperty<ArtworkCache?> PreviewCacheProperty =
        AvaloniaProperty.RegisterAttached<RemoteArtworkThumbnail, Control, ArtworkCache?>("PreviewCache", inherits: true);

    private CancellationTokenSource? _request;
    private ArtworkCache.Lease? _previewLease;
    private bool _inViewport;
    private bool _hasFailed;

    public Func<int, CancellationTokenSource, Task<Bitmap?>>? Loader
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
        // The first viewport event may arrive before layout, when Bounds is still empty, and a list
        // that is never scrolled sends no second one: the thumbnail would stay blank forever.
        LayoutUpdated += RetryAfterLayout;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EffectiveViewportChanged -= UpdateViewport;
        LayoutUpdated -= RetryAfterLayout;
        _inViewport = false;
        ResetPreview();
        base.OnDetachedFromVisualTree(e);
    }

    private void RetryAfterLayout(object? sender, EventArgs e)
    {
        if (_inViewport)
        {
            LayoutUpdated -= RetryAfterLayout;
            return;
        }

        // Keep waiting until the item is actually laid out and on screen.
        if (!IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        LayoutUpdated -= RetryAfterLayout;
        _inViewport = true;
        _ = LoadAsync();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != LoaderProperty)
            return;

        ResetPreview();
        // Realized rows in a short list may never send a viewport event; treat "on screen" as enough.
        if (this.IsAttachedToVisualTree() && (_inViewport || IsEffectivelyVisible))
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

        int width = DecodeWidth;
        if (GetValue(PreviewCacheProperty)?.TryGetPreview(load, width) is { } cached)
        {
            _previewLease = cached;
            Source = cached.Bitmap;
            return;
        }

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var image = await load(width, request);
            if (_request != request)
            {
                image?.Dispose();
                return;
            }

            // Keep this request active until the dispatcher applies its result.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_request != request)
                {
                    image?.Dispose();
                    return;
                }

                if (image is not null)
                    _previewLease = GetValue(PreviewCacheProperty)?.KeepPreview(load, width, image);
                Source = image;
                HasFailed = image is null;
            });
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
        if (_previewLease is { } lease)
        {
            _previewLease = null;
            lease.Dispose();
        }
        else
        {
            image?.Dispose();
        }
        HasFailed = false;
    }

    private void CancelRequest()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }
}
