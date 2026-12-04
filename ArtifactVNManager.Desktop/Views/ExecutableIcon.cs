using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ArtifactVNManager.Views;

public sealed class ExecutableIcon : Image
{
    public static readonly StyledProperty<string?> FilePathProperty = AvaloniaProperty.Register<ExecutableIcon, string?>(nameof(FilePath));

    private int _version;
    private static readonly ArtworkCache Icons = new(capacity: 64, maxCachedPixels: 1024);
    private ArtworkCache.Lease? _icon;

    public string? FilePath
    {
        get => GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _version++;
        Replace(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FilePathProperty && this.IsAttachedToVisualTree())
            _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        int version = ++_version;
        Replace(null);
        if (!OperatingSystem.IsWindows() || FilePath is not { } path || !Path.IsPathFullyQualified(path)
            || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return;

        var icon = await Icons.GetAsync(path, 32, static (file, _) => WindowsExecutableIcon.Read(file)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (version == _version)
                Replace(icon);
            else
                icon?.Dispose();
        }, DispatcherPriority.Background);
    }

    private void Replace(ArtworkCache.Lease? icon)
    {
        var previous = _icon;
        _icon = icon;
        Source = icon?.Bitmap;
        previous?.Dispose();
    }
}

internal static class WindowsExecutableIcon
{
    private const int Size = 32;
    private const int Stride = Size * 4;

    public static Bitmap? Read(string path)
    {
        uint result = ExtractIconExW(path, 0, out nint icon, 0, 1);
        if (result is 0 or uint.MaxValue || icon == 0)
            return null;

        try
        {
            nint dc = CreateCompatibleDC(0);
            if (dc == 0)
                return null;
            try
            {
                var header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = Size, Height = -Size,
                    Planes = 1, BitCount = 32
                };
                nint dib = CreateDIBSection(dc, in header, 0, out nint pixels, 0, 0);
                if (dib == 0)
                    return null;
                try
                {
                    nint previous = SelectObject(dc, dib);
                    if (previous == 0 || previous == -1)
                        return null;
                    try
                    {
                        return Render(dc, icon, pixels);
                    }
                    finally
                    {
                        SelectObject(dc, previous);
                    }
                }
                finally
                {
                    DeleteObject(dib);
                }
            }
            finally
            {
                DeleteDC(dc);
            }
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static Bitmap? Render(nint dc, nint icon, nint pixels)
    {
        const int length = Size * Stride;
        var black = new byte[length];
        var white = new byte[length];
        Array.Fill(white, byte.MaxValue);
        if (!DrawOn(black) || !DrawOn(white))
            return null;

        // Drawing on two backgrounds recovers alpha for both ARGB and older mask-based icons.
        for (int index = 0; index < length; index += 4)
        {
            int light = Math.Max(white[index] - black[index],
                Math.Max(white[index + 1] - black[index + 1], white[index + 2] - black[index + 2]));
            black[index + 3] = (byte)(255 - Math.Clamp(light, 0, 255));
        }
        Marshal.Copy(black, 0, pixels, length);
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels, new PixelSize(Size, Size), new Vector(96, 96), Stride);

        bool DrawOn(byte[] background)
        {
            Marshal.Copy(background, 0, pixels, length);
            if (!DrawIconEx(dc, 0, 0, icon, Size, Size, 0, 0, 3) || !GdiFlush())
                return false;
            Marshal.Copy(pixels, background, 0, length);
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string file, int iconIndex, out nint largeIcon, nint smallIcon, uint count);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint dc, in BitmapInfoHeader header, uint usage,
        out nint pixels, nint section, uint offset);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint SelectObject(nint dc, nint handle);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(nint handle);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool GdiFlush();
}
