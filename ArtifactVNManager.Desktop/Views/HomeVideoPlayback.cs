using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibVLCSharp.Shared;

namespace ArtifactVNManager.Views;

internal sealed class HomeVideoPlayback : IDisposable
{
    private readonly LibVLC _library;
    private readonly MediaPlayer _player;
    private readonly object _frames = new();
    private IntPtr _allocation;
    private IntPtr _pixels;
    private byte[]? _latestFrame;
    private PixelSize _size;
    private int _stride;
    private bool _newFrame;
    private volatile bool _hasDisplayedFrame;

    public HomeVideoPlayback(bool muted)
    {
        LibVLCSharp.Shared.Core.Initialize();
        // Keep decoder buffers independent of the video output when playback is stopped early.
        _library = new LibVLC("--no-video-title-show", "--no-avcodec-dr");
        try
        {
            _player = new MediaPlayer(_library);
            try
            {
                SetMuted(muted);
                _player.SetVideoCallbacks(LockFrame, null, DisplayFrame);
                _player.SetVideoFormatCallbacks(ConfigureFrames, ReleaseFrames);
                _player.EndReached += OnFinished;
                _player.EncounteredError += OnFailed;
            }
            catch
            {
                _player.Dispose();
                throw;
            }
        }
        catch
        {
            _library.Dispose();
            throw;
        }
    }

    public event EventHandler? Finished;
    public event EventHandler? Failed;

    public bool HasDisplayedFrame => _hasDisplayedFrame;

    public bool Play(string path)
    {
        using var media = new Media(_library, path, FromType.FromPath);
        return _player.Play(media);
    }

    public bool Restart()
    {
        using var media = _player.Media;
        if (media is null)
            return false;

        // Reopen the input without discarding the audio output and its mute state.
        _player.Media = media;
        _hasDisplayedFrame = false;
        return _player.Play();
    }

    public void SetPaused(bool paused) => _player.SetPause(paused);

    public void SetMuted(bool muted) => _player.Mute = muted;

    private void OnFinished(object? sender, EventArgs args) => Finished?.Invoke(this, args);
    private void OnFailed(object? sender, EventArgs args) => Failed?.Invoke(this, args);

    public bool TryCopyFrame(ref WriteableBitmap? bitmap)
    {
        lock (_frames)
        {
            if (!_newFrame || _latestFrame is null)
                return false;

            if (bitmap?.PixelSize != _size)
            {
                bitmap?.Dispose();
                bitmap = new WriteableBitmap(_size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }

            using var target = bitmap.Lock();
            var bytesPerRow = _size.Width * 4;
            if (target.RowBytes == _stride)
                Marshal.Copy(_latestFrame, 0, target.Address, _latestFrame.Length);
            else
                for (var line = 0; line < _size.Height; line++)
                    Marshal.Copy(_latestFrame, line * _stride, target.Address + line * target.RowBytes, bytesPerRow);

            _newFrame = false;
            return true;
        }
    }

    private uint ConfigureFrames(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitch,
        ref uint lines)
    {
        if (width == 0 || height == 0)
            return 0;

        // Direct3D surfaces need to keep their size during LibVLC's format negotiation.
        string inputChroma = Marshal.PtrToStringAnsi(chroma, 4);
        double scale = inputChroma is "DX11" or "DX10" or "DXA9" or "DXA0"
            ? 1d
            : Math.Min(1d, Math.Min(1280d / width, 720d / height));
        var pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        var stride = (pixelWidth * 4 + 31) & ~31;
        var bufferHeight = (pixelHeight + 31) & ~31;

        lock (_frames)
        {
            FreeFrames();
            try
            {
                _latestFrame = new byte[stride * pixelHeight];
                _allocation = Marshal.AllocHGlobal(stride * bufferHeight + 31);
            }
            catch (OutOfMemoryException)
            {
                FreeFrames();
                return 0;
            }

            // LibVLC requires 32-byte-aligned planes. RV32 maps to opaque BGRA on the desktop runtimes we ship.
            _pixels = _allocation + (int)((32 - (_allocation.ToInt64() & 31)) & 31);
            _stride = stride;
            _size = new PixelSize(pixelWidth, pixelHeight);
            Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
            width = (uint)pixelWidth;
            height = (uint)pixelHeight;
            pitch = (uint)stride;
            lines = (uint)bufferHeight;
            return 1;
        }
    }

    private IntPtr LockFrame(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, _pixels);
        return _pixels;
    }

    private void DisplayFrame(IntPtr opaque, IntPtr picture)
    {
        lock (_frames)
        {
            if (picture == _pixels && picture != IntPtr.Zero && _latestFrame is not null)
            {
                // 原生缓冲区会被下一帧复用。把本帧复制到托管缓冲区供界面刷新读取。
                Marshal.Copy(picture, _latestFrame, 0, _latestFrame.Length);
                _newFrame = true;
                _hasDisplayedFrame = true;
            }
        }
    }

    private void ReleaseFrames(ref IntPtr opaque)
    {
        lock (_frames)
            FreeFrames();
    }

    private void FreeFrames()
    {
        Marshal.FreeHGlobal(_allocation);
        _allocation = _pixels = IntPtr.Zero;
        _latestFrame = null;
        _newFrame = false;
    }

    public void Dispose()
    {
        _player.EndReached -= OnFinished;
        _player.EncounteredError -= OnFailed;
        _player.Stop();
        _player.Dispose();
        _library.Dispose();
        lock (_frames)
            FreeFrames();
    }
}
