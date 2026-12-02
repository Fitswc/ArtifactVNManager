using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace ArtifactVNManager.Views;

public sealed class LocalArtwork : Image
{
    public static readonly StyledProperty<string?> FilePathProperty = AvaloniaProperty.Register<LocalArtwork, string?>(nameof(FilePath));

    public string? FilePath
    {
        get => GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    public int DecodeWidth { get; set; } = 480;
    public int PreviewDecodeWidth { get; set; }
    public bool LoadInViewport { get; set; }
    public bool CacheThumbnail { get; set; }
    public bool LandscapeOnly { get; set; }

    private bool _inViewport;
    private int _request;
    private IDisposable? _bitmapOwner;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (LoadInViewport)
            EffectiveViewportChanged += OnEffectiveViewportChanged;
        else
            _ = LoadAsync(FilePath);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FilePathProperty)
            Reload();
    }

    internal void Reload()
    {
        if (this.IsAttachedToVisualTree() && (!LoadInViewport || _inViewport))
            _ = LoadAsync(FilePath);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EffectiveViewportChanged -= OnEffectiveViewportChanged;
        _inViewport = false;
        _request++;
        Swap(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        bool inViewport = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
        if (_inViewport == inViewport)
            return;

        _inViewport = inViewport;
        _ = LoadAsync(inViewport ? FilePath : null);
    }

    // Decoding a full-size artwork is CPU and memory heavy; rapid selection changes used to queue one
    // decode per click. Two lanes keep the pipeline busy without starving the UI thread.
    private static readonly SemaphoreSlim DecodeSlots = new(3);

    private async Task LoadAsync(string? path)
    {
        var request = ++_request;
        var preview = path is not null && PreviewDecodeWidth > 0
            ? LocalThumbnailCache.TryGetReady(path, PreviewDecodeWidth) : null;
        Swap(preview?.Bitmap, preview);
        if (path is null)
            return;

        var width = DecodeWidth;
        if (CacheThumbnail)
        {
            var lease = await LocalThumbnailCache.GetAsync(path, width);
            if (request == _request)
                Swap(lease?.Bitmap, lease);
            else
                lease?.Dispose();
            return;
        }

        await DecodeSlots.WaitAsync();
        try
        {
            // Queued behind other decodes: if the selection moved on, skip the work entirely instead
            // of decoding and throwing the bitmap away.
            if (request != _request)
                return;

            // The artwork cache keeps a few decoded backdrops alive, so switching back is free.
            var lease = await LocalThumbnailCache.GetArtworkAsync(path, width);
            if (lease is null)
                return;

            if (request == _request)
                Swap(lease.Bitmap, lease);
            else
                lease.Dispose();
        }
        finally
        {
            DecodeSlots.Release();
        }
    }

    private void Swap(Bitmap? next, IDisposable? owner = null)
    {
        if (LandscapeOnly && next is not null && !IsLandscape(next))
        {
            owner?.Dispose();
            next = null;
            owner = null;
        }

        var previous = _bitmapOwner;
        _bitmapOwner = owner;
        if (Source != next)
            Source = next;
        previous?.Dispose();
    }

    internal static Bitmap? Decode(string path, int width, bool landscapeOnly = false)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var bitmap = Bitmap.DecodeToWidth(stream, width);
            if (!landscapeOnly || IsLandscape(bitmap))
                return bitmap;

            bitmap.Dispose();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsLandscape(Bitmap bitmap) => bitmap.PixelSize.Width > bitmap.PixelSize.Height;
}
