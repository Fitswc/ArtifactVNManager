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
        // Keep waiting until the item is actually laid out.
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
        // 离开视口不取消：解码被取消后不会再触第二次，缩略图会永久留空（详情页第二行角色头像
        // 就是这个状态）。真正需要止损的是控件被移出可视树或 Loader 换了，那两条路径各自取消。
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
        Bitmap? image = null;
        try
        {
            image = await load(width, request).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
                                          or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // A failed load leaves image null, and that is what HasFailed reports.
        }
        finally
        {
            bool applied = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_request != request)
                    return false;

                _request = null;
                if (image is not null)
                    _previewLease = GetValue(PreviewCacheProperty)?.KeepPreview(load, width, image);
                Source = image;
                HasFailed = image is null;
                return true;
            }, DispatcherPriority.Background);
            if (!applied)
                image?.Dispose();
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
