using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibVLCSharp.Shared;

namespace ArtifactVNManager.Views;

internal sealed class HomeVideoPlayback : IDisposable
{
    // 缩略图按播放位置取，而不是按帧计数：4 秒通常已经过了片头黑场和 logo，
    // 而且结果不随帧率、丢帧或机器快慢漂移。
    private static readonly TimeSpan ThumbnailPosition = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ThumbnailPositionTolerance = TimeSpan.FromMilliseconds(250);
    // start-time 被容器忽略时，最多再等这么久就用手上这一帧，避免预览迟迟不出现。
    private static readonly TimeSpan CaptureWaitLimit = TimeSpan.FromMilliseconds(800);

    private readonly LibVLC _library;
    private readonly MediaPlayer _player;
    private readonly object _frames = new();
    private readonly int _thumbnailWidth;
    private readonly TaskCompletionSource<CapturedFrame?>? _capture;
    private IntPtr _allocation;
    private IntPtr _pixels;
    private byte[]? _latestFrame;
    private PixelSize _size;
    private int _stride;
    private TimeSpan _capturePosition;
    private long _captureStarted;
    private long _playbackTime;
    private bool _newFrame;
    private volatile bool _hasDisplayedFrame;

    public HomeVideoPlayback(bool muted) : this(muted, thumbnailWidth: 0)
    {
    }

    private HomeVideoPlayback(bool muted, int thumbnailWidth)
    {
        _thumbnailWidth = thumbnailWidth;
        if (thumbnailWidth > 0)
            _capture = new(TaskCreationOptions.RunContinuationsAsynchronously);

        LibVLCSharp.Shared.Core.Initialize();
        // Keep decoder buffers independent of the video output when playback is stopped early.
        string[] options = ["--no-video-title-show", "--no-avcodec-dr"];
        _library = new LibVLC(_capture is null ? options : [.. options, "--no-audio"]);
        try
        {
            _player = new MediaPlayer(_library);
            try
            {
                if (_capture is null)
                    SetMuted(muted);
                else
                    // 在 vout 回调里不去问 LibVLC 当前时间（有重入风险），改由事件推动。
                    _player.TimeChanged += OnTimeChanged;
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

    internal static Task<Bitmap?> ReadThumbnailAsync(string path, int width, CancellationToken token) =>
        Task.Run<Bitmap?>(async () =>
        {
            if (!File.Exists(path))
                return null;

            try
            {
                // 先按目标位置取帧；短于目标位置的片子会直接走到结尾，退回第一帧。
                var frame = await ReadFrameAsync(path, width, ThumbnailPosition, token)
                    ?? await ReadFrameAsync(path, width, TimeSpan.Zero, token);
                if (frame is not { } captured)
                    return null;

                token.ThrowIfCancellationRequested();
                var bitmap = CreateBitmap(captured.Size);
                try
                {
                    CopyPixels(bitmap, captured.Pixels, captured.Stride);
                    return bitmap;
                }
                catch
                {
                    bitmap.Dispose();
                    throw;
                }
            }
            catch (Exception error) when (error is TimeoutException or VLCException or DllNotFoundException or BadImageFormatException)
            {
                return null;
            }
        }, token);

    private static async Task<CapturedFrame?> ReadFrameAsync(string path, int width, TimeSpan position,
        CancellationToken token)
    {
        using var decoder = new HomeVideoPlayback(muted: true, thumbnailWidth: Math.Clamp(width, 1, 1280));
        if (!decoder.Play(path, position))
            return null;

        // start-time 正常能让第一帧就落在目标位置（几百毫秒出图）；个别容器忽略它时，
        // DisplayFrame 里有等待上限，最多 CaptureWaitLimit 就用当前帧，不会让预览干等几秒。
        return await decoder._capture!.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
    }

    public bool Play(string path, TimeSpan capturePosition = default)
    {
        _capturePosition = capturePosition;
        _captureStarted = Stopwatch.GetTimestamp();
        using var media = new Media(_library, path, FromType.FromPath);
        if (capturePosition > TimeSpan.Zero)
            media.AddOption($":start-time={capturePosition.TotalSeconds.ToString(CultureInfo.InvariantCulture)}");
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

    private void OnFinished(object? sender, EventArgs args)
    {
        _capture?.TrySetResult(null);
        Finished?.Invoke(this, args);
    }

    private void OnFailed(object? sender, EventArgs args)
    {
        _capture?.TrySetResult(null);
        Failed?.Invoke(this, args);
    }

    public bool TryCopyFrame(ref WriteableBitmap? bitmap)
    {
        lock (_frames)
        {
            if (!_newFrame || _latestFrame is null)
                return false;

            if (bitmap?.PixelSize != _size)
            {
                bitmap?.Dispose();
                bitmap = CreateBitmap(_size);
            }

            CopyPixels(bitmap, _latestFrame, _stride);
            _newFrame = false;
            return true;
        }
    }

    private static WriteableBitmap CreateBitmap(PixelSize size) =>
        new(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);

    private static void CopyPixels(WriteableBitmap bitmap, byte[] pixels, int stride)
    {
        using var target = bitmap.Lock();
        if (target.RowBytes == stride)
            Marshal.Copy(pixels, 0, target.Address, pixels.Length);
        else
            for (int row = 0; row < bitmap.PixelSize.Height; row++)
                Marshal.Copy(pixels, row * stride, target.Address + row * target.RowBytes, bitmap.PixelSize.Width * 4);
    }

    private uint ConfigureFrames(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitch,
        ref uint lines)
    {
        if (width == 0 || height == 0)
            return 0;

        // Direct3D surfaces need to keep their size during LibVLC's format negotiation.
        string inputChroma = Marshal.PtrToStringAnsi(chroma, 4);
        int maxWidth = _capture is null ? 1280 : _thumbnailWidth;
        int maxHeight = Math.Max(1, maxWidth * 9 / 16);
        double scale = inputChroma is "DX11" or "DX10" or "DXA9" or "DXA0"
            ? 1d
            : Math.Min(1d, Math.Min((double)maxWidth / width, (double)maxHeight / height));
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

    // 播放位置已经到达抓取点（含容差，避免卡在边界上永远取不到帧）。
    private bool ReachedCapturePosition() =>
        _capturePosition <= TimeSpan.Zero
        || TimeSpan.FromMilliseconds(Math.Max(0, _playbackTime)) + ThumbnailPositionTolerance >= _capturePosition;

    private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs args) => _playbackTime = args.Time;

    private void DisplayFrame(IntPtr opaque, IntPtr picture)
    {
        lock (_frames)
        {
            if (picture == _pixels && picture != IntPtr.Zero && _latestFrame is not null)
            {
                if (_capture is { } capture)
                {
                    if (capture.Task.IsCompleted)
                        return;

                    // 到目标位置就取帧；start-time 被忽略时也不再无限等，超过预算就用当前帧。
                    if (!ReachedCapturePosition() && Stopwatch.GetElapsedTime(_captureStarted) < CaptureWaitLimit)
                        return;

                    Marshal.Copy(picture, _latestFrame, 0, _latestFrame.Length);
                    capture.TrySetResult(new CapturedFrame(_latestFrame, _size, _stride));
                    _hasDisplayedFrame = true;
                    return;
                }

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
        if (_capture is not null)
            _player.TimeChanged -= OnTimeChanged;
        _player.Stop();
        _player.Dispose();
        _library.Dispose();
        lock (_frames)
            FreeFrames();
    }

    private sealed record CapturedFrame(byte[] Pixels, PixelSize Size, int Stride);
}
