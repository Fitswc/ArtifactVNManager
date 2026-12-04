using System;
using System.Collections.Generic;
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
        CancellationToken cancellationToken, int segmentConcurrency = 6)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            if (await TryDownloadSegmentsAsync(playlist, destinationPath, progress, timeout.Token, segmentConcurrency)
                .ConfigureAwait(false))
                return;
            await RecordStreamAsync(playlist, destinationPath, progress, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new IOException("Steam 宣传片录制超时，可以重试。");
        }
    }

    private const long MaxTrailerBytes = 512L * 1024 * 1024;

    // Most Steam trailers are HLS now; fetching segments in parallel beats recording a real-time
    // playback. Anything unexpected (encryption, byte ranges, live playlists) falls back to the
    // recorder instead of producing a broken file.
    private static async Task<bool> TryDownloadSegmentsAsync(Uri playlist, string destinationPath,
        IProgress<double> progress, CancellationToken cancellationToken, int segmentConcurrency)
    {
        try
        {
            return await DownloadSegmentsAsync(playlist, destinationPath, progress, cancellationToken,
                Math.Clamp(segmentConcurrency, 1, 8)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Fall back to recording; the caller reports the eventual failure.
        }

        if (File.Exists(destinationPath))
            File.Delete(destinationPath);
        return false;
    }

    private static async Task<bool> DownloadSegmentsAsync(Uri playlist, string destinationPath,
        IProgress<double> progress, CancellationToken token, int segmentConcurrency)
    {
        Uri media = playlist;
        string text = await Client.GetStringAsync(media, token).ConfigureAwait(false);
        // 独立音轨的分片只有视频变体，fMP4 分片拼接出来没有索引且与 .ts 扩展名不符。两种都交给录制路径。
        if (NeedsMuxedRecording(text))
            return false;
        for (int depth = 0; depth < 4 && text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal); depth++)
        {
            if (BestVariant(text, media) is not { } best)
                return false;
            media = best;
            text = await Client.GetStringAsync(media, token).ConfigureAwait(false);
            if (NeedsMuxedRecording(text))
                return false;
        }

        if (text.Contains("#EXT-X-KEY", StringComparison.Ordinal)
            || text.Contains("#EXT-X-BYTERANGE", StringComparison.Ordinal)
            || text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal)
            || !text.Contains("#EXTINF", StringComparison.Ordinal)
            || !text.Contains("#EXT-X-ENDLIST", StringComparison.Ordinal))
            return false;

        var segments = Segments(text, media);
        if (segments.Count == 0)
            return false;

        var buffers = new byte[segments.Count][];
        long downloaded = 0;
        long known = 0;
        await Parallel.ForEachAsync(segments, new ParallelOptions
        {
            MaxDegreeOfParallelism = segmentConcurrency,
            CancellationToken = token
        }, async (segment, request) =>
        {
            using var response = await Client.GetAsync(segment.Address, HttpCompletionOption.ResponseHeadersRead, request)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? length = response.Content.Headers.ContentLength;
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(request).ConfigureAwait(false);
            long total = Interlocked.Add(ref downloaded, bytes.Length);
            if (total > MaxTrailerBytes)
                throw new InvalidDataException("片头视频超过大小上限。");
            Interlocked.Add(ref known, length ?? bytes.Length);
            buffers[segment.Index] = bytes;
            progress.Report((double)total / Math.Max(Interlocked.Read(ref known), total));
        }).ConfigureAwait(false);

        await using var output = File.Create(destinationPath);
        foreach (byte[] bytes in buffers)
            await output.WriteAsync(bytes, token).ConfigureAwait(false);
        return true;
    }

    // 独立音轨会丢音；fMP4（EXT-X-MAP）拼接没有索引，也和 .ts 扩展名不符。
    internal static bool NeedsMuxedRecording(string playlist) =>
        playlist.Contains("#EXT-X-MAP:", StringComparison.Ordinal)
        || playlist.Contains("#EXT-X-MEDIA:", StringComparison.Ordinal)
        && playlist.Contains("TYPE=AUDIO", StringComparison.Ordinal);

    private static Uri? BestVariant(string text, Uri baseUri)
    {
        Uri? best = null;
        long bestBandwidth = -1;
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            if (!lines[index].StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
                continue;
            long bandwidth = Bandwidth(lines[index]);
            for (int next = index + 1; next < lines.Length; next++)
            {
                string candidate = lines[next].Trim();
                if (candidate.Length == 0 || candidate[0] == '#')
                    continue;
                if (bandwidth > bestBandwidth && Uri.TryCreate(baseUri, candidate, out var variant))
                {
                    bestBandwidth = bandwidth;
                    best = variant;
                }
                break;
            }
        }

        return best;
    }

    private static long Bandwidth(string line)
    {
        int start = line.IndexOf("BANDWIDTH=", StringComparison.Ordinal);
        if (start < 0)
            return 0;
        start += "BANDWIDTH=".Length;
        int end = start;
        while (end < line.Length && char.IsAsciiDigit(line[end]))
            end++;
        return long.TryParse(line.AsSpan(start, end - start), out long value) ? value : 0;
    }

    private static List<(Uri Address, int Index)> Segments(string text, Uri baseUri)
    {
        var result = new List<(Uri, int)>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                if (MapUri(line) is { } map && Uri.TryCreate(baseUri, map, out var init))
                    result.Add((init, result.Count));
                continue;
            }

            if (line.Length == 0 || line[0] == '#')
                continue;
            if (Uri.TryCreate(baseUri, line, out var segment))
                result.Add((segment, result.Count));
        }

        return result;
    }

    private static string? MapUri(string line)
    {
        int start = line.IndexOf("URI=\"", StringComparison.Ordinal);
        if (start < 0)
            return null;
        start += "URI=\"".Length;
        int end = line.IndexOf('"', start);
        return end > start ? line[start..end] : null;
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
        using var library = new LibVLC("--no-video-title-show", "--intf=dummy", "--vout=dummy", "--aout=dummy",
            "--avcodec-hw=none");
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
