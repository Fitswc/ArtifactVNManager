using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace GalManager.Views;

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
        if (change.Property == FilePathProperty && this.IsAttachedToVisualTree() && (!LoadInViewport || _inViewport))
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

        var bitmap = await Task.Run(() => Decode(path, width));
        if (request == _request)
            Swap(bitmap, bitmap);
        else
            bitmap?.Dispose();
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
