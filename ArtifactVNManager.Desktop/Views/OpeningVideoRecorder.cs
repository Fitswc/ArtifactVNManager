using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;

namespace ArtifactVNManager.Views;

/// <summary>
/// Writes an HLS/DASH trailer to a local file through LibVLC. Steam no longer publishes
/// progressive mp4/webm for most apps, so the manifest has to be recorded instead of downloaded.
/// </summary>
internal static class OpeningVideoRecorder
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task RecordAsync(Uri playlist, string destinationPath, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await RecordStreamAsync(playlist, destinationPath, progress, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new IOException("Steam 宣传片录制超时，可以重试。");
        }
    }

    private static async Task RecordStreamAsync(Uri playlist, string destinationPath, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        TimeSpan duration = await ReadDurationAsync(Client, playlist, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        LibVLCSharp.Shared.Core.Initialize();
        // Recording only needs the decoded stream; a real video/audio output would fight the
        // sout for buffers and surface "thread_get_buffer() failed".
        using var library = new LibVLC("--no-video-title-show", "--intf=dummy", "--vout=dummy", "--aout=dummy");
        using var media = new Media(library, playlist.AbsoluteUri, FromType.FromLocation);
        // mp4 needs finalization that a killed stream never reaches, so record as mpeg-ts.
        media.AddOption($":sout=#std{{access=file,mux=ts,dst={destinationPath}}}");
        media.AddOption(":sout-keep");
        media.AddOption(":network-caching=3000");
        // The master playlist is adaptive; without this VLC may record the lowest bandwidth variant.
        media.AddOption(":adaptive-logic=highest");
        using var player = new MediaPlayer(library);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.EndReached += (_, _) => finished.TrySetResult();
        player.EncounteredError += (_, _) => finished.TrySetException(new InvalidOperationException("LibVLC 无法读取这个视频流。"));
        if (!player.Play(media))
            throw new InvalidOperationException("LibVLC 拒绝打开这个视频流。");

        while (!finished.Task.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (duration > TimeSpan.Zero)
                progress.Report(Math.Clamp(player.Time / duration.TotalMilliseconds, 0, 1));
            await Task.Delay(400, cancellationToken).ConfigureAwait(false);
        }

        await finished.Task.ConfigureAwait(false);
        if (!File.Exists(destinationPath) || new FileInfo(destinationPath).Length == 0)
            throw new IOException("录制结束但没有产生文件。");
        progress.Report(1);
    }

    internal static async Task<TimeSpan> ReadDurationAsync(HttpClient client, Uri playlist, CancellationToken cancellationToken,
        int depth = 0)
    {
        if (depth >= 4)
            return TimeSpan.Zero;
        using var response = await client.GetAsync(playlist, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(1024 * 1024, cancellationToken).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal))
        {
            string[] lines = text.Split('\n');
            for (int index = 0; index < lines.Length; index++)
            {
                if (!lines[index].StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
                    continue;
                for (int next = index + 1; next < lines.Length; next++)
                {
                    string candidate = lines[next].Trim();
                    if (candidate.Length == 0 || candidate[0] == '#')
                        continue;
                    if (Uri.TryCreate(playlist, candidate, out var variant))
                        return await ReadDurationAsync(client, variant, cancellationToken, depth + 1).ConfigureAwait(false);
                    break;
                }
            }

            return TimeSpan.Zero;
        }

        double seconds = 0;
        foreach (string line in text.Split('\n'))
        {
            if (!line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                continue;
            var duration = line.AsSpan("#EXTINF:".Length);
            int separator = duration.IndexOf(',');
            if (separator >= 0)
                duration = duration[..separator];
            if (double.TryParse(duration.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                seconds += parsed;
        }

        return TimeSpan.FromSeconds(seconds);
    }
}
