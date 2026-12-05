using System;
using System.Collections.Generic;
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
using SkiaSharp;

namespace ArtifactVNManager.Views;

internal sealed class HomeVideoPlayback : IDisposable
{
    // 缩略图按播放位置取，而不是按帧计数：4 秒通常已经过了片头黑场和 logo，
    // 而且结果不随帧率、丢帧或机器快慢漂移。
    private static readonly TimeSpan ThumbnailPosition = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ThumbnailPositionTolerance = TimeSpan.FromMilliseconds(250);
    // start-time 被容器忽略时，最多再等这么久就用手上这一帧，避免预览迟迟不出现。
    private static readonly TimeSpan CaptureWaitLimit = TimeSpan.FromMilliseconds(800);
    private static readonly SKSamplingOptions FrameSampling = new(SKFilterMode.Linear);
    // LibVLC 的插件扫描按进程只做一次（实测首次 libvlc_new 约 0.5–0.9 秒），实例必须复用。
    private static readonly object LibrariesGate = new();
    private static readonly Dictionary<string, LibVLC> Libraries = [];

    private readonly LibVLC _library;
    private readonly MediaPlayer _player;
    private readonly object _frames = new();
    private readonly int _thumbnailWidth;
    private readonly TaskCompletionSource<CapturedFrame?>? _capture;
    private IntPtr _allocation;
    private IntPtr _pixels;
    private byte[]? _latestFrame;
    private SKPixmap? _nativeFrame;
    private SKPixmap? _scaledFrame;
    private PixelSize _size;
    private int _stride;
    private TimeSpan _capturePosition;
    private long _captureStarted;
    private long _playbackTime;
    private bool _newFrame;
    private volatile bool _hasDisplayedFrame;

    public HomeVideoPlayback(bool muted, string decodeMode = "auto")
        : this(muted, thumbnailWidth: 0, decodeMode)
    {
    }

    // 内存 vout 只吃 CPU 平面，硬件解码的帧会被拒收再回退，所以两种模式都走软件解码。
    private static string[] DecodeOptions(string mode) => mode switch
    {
        // Non-spec-compliant decoding is faster but can misrender rare streams.
        "fast" => ["--avcodec-hw=none", "--avcodec-fast"],
        _ => ["--avcodec-hw=none"]
    };

    private static string[] Options(string decodeMode, bool capture) =>
    [
        "--no-video-title-show", "--no-avcodec-dr",
        .. capture ? ["--avcodec-hw=none"] : DecodeOptions(decodeMode),
        .. capture ? ["--no-audio"] : Array.Empty<string>()
    ];

    private static LibVLC SharedLibrary(string[] options)
    {
        string key = string.Join('\u001f', options);
        lock (LibrariesGate)
        {
            if (Libraries.TryGetValue(key, out var library))
                return library;
            LibVLCSharp.Shared.Core.Initialize();
            library = new LibVLC(options);
            Libraries[key] = library;
            return library;
        }
    }

    /// <summary>在主页视频之前把实例建好，避免第一次播放承担插件扫描。</summary>
    internal static void Prewarm(string decodeMode = "auto")
    {
        string[] playback = Options(decodeMode, capture: false);
        string[] capture = Options("auto", capture: true);
        _ = Task.Run(() =>
        {
            try
            {
                _ = SharedLibrary(playback);
                _ = SharedLibrary(capture);
            }
            catch (Exception error) when (error is VLCException or DllNotFoundException or BadImageFormatException)
            {
                Trace.TraceWarning($"无法预热 LibVLC：{error.Message}");
            }
        });
    }

    private HomeVideoPlayback(bool muted, int thumbnailWidth, string decodeMode = "auto")
    {
        _thumbnailWidth = thumbnailWidth;
        DecodeMode = decodeMode;
        if (thumbnailWidth > 0)
            _capture = new(TaskCreationOptions.RunContinuationsAsynchronously);

        _library = SharedLibrary(Options(decodeMode, capture: _capture is not null));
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

    public event EventHandler? Finished;
    public event EventHandler? Failed;
    
    internal string DecodeMode { get; }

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
        _playbackTime = 0;
        _hasDisplayedFrame = false;
        using var media = new Media(_library, path, FromType.FromPath);
        // Local files need little buffering; the default 300 ms is visible in the first frame.
        media.AddOption(":file-caching=100");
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
        // The decoder can hold this lock while it allocates or scales a frame.
        if (!Monitor.TryEnter(_frames))
            return false;

        try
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
        finally
        {
            Monitor.Exit(_frames);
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

        // VLC 3 probes hardware surfaces even in software mode. Reject them before it builds an RGB converter.
        if (Marshal.PtrToStringAnsi(chroma, 4) is "DX11" or "DX10" or "DXA9" or "DXA0"
            or "VAOP" or "VAO0" or "VDV0" or "VDV2" or "VDV4" or "VDOR"
            or "CVPN" or "CVPY" or "CVPI" or "CVPB" or "CVPP" or "ANOP" or "MMAL")
            return 0;

        lock (_frames)
        {
            FreeFrames();
            try
            {
                int sourceWidth = checked((int)width);
                int sourceHeight = checked((int)height);
                int sourceStride = checked(sourceWidth * 4 + 31) & ~31;
                int sourceLines = checked(sourceHeight + 31) & ~31;
                int maxWidth = _capture is null ? 1280 : _thumbnailWidth;
                int maxHeight = Math.Max(1, maxWidth * 9 / 16);
                double scale = Math.Min(1d, Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight));
                int pixelWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
                int pixelHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
                _size = new PixelSize(pixelWidth, pixelHeight);
                _stride = (pixelWidth * 4 + 31) & ~31;

                // Resize in Skia and request packed BGRA directly, without VLC's RV32 mask negotiation.
                _allocation = Marshal.AllocHGlobal(checked(sourceStride * sourceLines + 31));
                _pixels = _allocation + (int)((32 - (_allocation.ToInt64() & 31)) & 31);
                bool scaleFrame = scale < 1d;
                _latestFrame = GC.AllocateUninitializedArray<byte>(_stride * pixelHeight, pinned: scaleFrame);
                if (scaleFrame)
                {
                    _nativeFrame = new SKPixmap(
                        new SKImageInfo(sourceWidth, sourceHeight, SKColorType.Bgra8888, SKAlphaType.Opaque),
                        _pixels, sourceStride);
                    _scaledFrame = new SKPixmap(
                        new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Opaque),
                        Marshal.UnsafeAddrOfPinnedArrayElement(_latestFrame, 0), _stride);
                }

                Marshal.Copy("BGRA"u8.ToArray(), 0, chroma, 4);
                pitch = (uint)sourceStride;
                lines = (uint)sourceLines;
                return 1;
            }
            catch (Exception error) when (error is OutOfMemoryException or OverflowException)
            {
                FreeFrames();
                return 0;
            }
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
            if (picture != _pixels || picture == IntPtr.Zero || _latestFrame is not { } frame)
                return;

            // 到目标位置就取帧；start-time 被忽略时也不再无限等，超过预算就用当前帧。
            if (_capture is not null && (_capture.Task.IsCompleted
                    || !ReachedCapturePosition() && Stopwatch.GetElapsedTime(_captureStarted) < CaptureWaitLimit))
                return;

            if (_nativeFrame is null)
                Marshal.Copy(picture, frame, 0, frame.Length);
            else if (!_nativeFrame.ScalePixels(_scaledFrame!, FrameSampling))
                return;

            if (_capture is null)
                _newFrame = true;
            else
                _capture.TrySetResult(new CapturedFrame(frame, _size, _stride));
            _hasDisplayedFrame = true;
        }
    }

    private void ReleaseFrames(ref IntPtr opaque)
    {
        lock (_frames)
            FreeFrames();
    }

    private void FreeFrames()
    {
        _scaledFrame?.Dispose();
        _nativeFrame?.Dispose();
        _scaledFrame = _nativeFrame = null;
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
        lock (_frames)
            FreeFrames();
    }

    private sealed record CapturedFrame(byte[] Pixels, PixelSize Size, int Stride);
}
