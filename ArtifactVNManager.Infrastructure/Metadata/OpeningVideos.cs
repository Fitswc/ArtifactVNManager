using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Data;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace ArtifactVNManager.Infrastructure.Metadata;

public enum OpeningVideoSource
{
    YouTube,
    Bilibili
}

public sealed record OpeningVideo(OpeningVideoSource Source, string Id, string Title, string Channel, string Duration,
    Uri? Thumbnail, bool NeedsFfmpeg)
{
    public string Address => Source == OpeningVideoSource.Bilibili
        ? OpeningVideos.BilibiliAddress(Id)
        : $"https://www.youtube.com/watch?v={Id}";
}

public sealed class BilibiliSearchRejectedException(bool canOpenWebSearch) : IOException(canOpenWebSearch
    ? "bilibili 暂时拒绝关键词搜索（HTTP 412）。可打开网页版搜索，再粘贴 BV 号或视频链接。"
    : "bilibili 暂时拒绝读取该视频（HTTP 412），请稍后重试。")
{
    public bool CanOpenWebSearch { get; } = canOpenWebSearch;
}

public sealed partial class OpeningVideos(AppDataPaths paths)
{
    private static readonly HttpClient ReleaseClient = new();
    private string ToolPath(string name, ToolRelease release) =>
        Path.Combine(paths.RootDirectory, "tools", release.Sha256, ToolFileName(name));

    public string? FindYtDlp() => FindInstalledTool("yt-dlp", YtDlpRelease);

    public string? FindFfmpeg() => FindInstalledTool("ffmpeg", FfmpegRelease);

    private string? FindInstalledTool(string name, Func<ToolRelease> release)
    {
        if (FindTool(name) is { } provided)
            return provided;

        try
        {
            string installed = ToolPath(name, release());
            return File.Exists(installed) ? installed : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public Task<string> InstallYtDlpAsync(IProgress<int?> progress, CancellationToken cancellationToken) =>
        InstallToolAsync("yt-dlp", YtDlpRelease(), archive: false, progress, cancellationToken);

    public Task<string> InstallFfmpegAsync(IProgress<int?> progress, CancellationToken cancellationToken) =>
        InstallToolAsync("FFmpeg", FfmpegRelease(), archive: true, progress, cancellationToken);

    private async Task<string> InstallToolAsync(string name, ToolRelease release, bool archive,
        IProgress<int?> progress, CancellationToken cancellationToken)
    {
        string installed = ToolPath(name.ToLowerInvariant(), release);
        string staged = $"{installed}.{Guid.NewGuid():N}.part";
        string download = archive ? $"{staged}.zip" : staged;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(archive ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(2));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
            await DownloadToolAssetAsync(release.Address, download, progress, timeout.Token).ConfigureAwait(false);
            await using (var file = File.OpenRead(download))
            {
                byte[] digest = await SHA256.HashDataAsync(file, timeout.Token).ConfigureAwait(false);
                if (!digest.AsSpan().SequenceEqual(Convert.FromHexString(release.Sha256)))
                    throw new InvalidDataException($"{name} 的 SHA-256 校验失败。");
            }
            if (archive)
            {
                progress.Report(null);
                using var zip = ZipFile.OpenRead(download);
                var entry = zip.Entries.FirstOrDefault(item => item.Name == Path.GetFileName(installed) && item.Length > 0)
                    ?? throw new InvalidDataException("压缩包缺少 FFmpeg 可执行文件。");
                await using var input = entry.Open();
                await using var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, timeout.Token).ConfigureAwait(false);
            }

            timeout.Token.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                File.Move(staged, installed);
            }
            catch (IOException) when (File.Exists(installed))
            {
                // Another ArtifactVNManager process published a complete download first.
            }
            progress.Report(100);
            return installed;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"安装 {name} 超时，可以重试。");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new IOException($"安装 {name} 失败。{error.Message}", error);
        }
        finally
        {
            DeleteStagingFile(staged);
            if (archive)
                DeleteStagingFile(download);
        }
    }

    private static async Task DownloadToolAssetAsync(string address, string destination, IProgress<int?> progress,
        CancellationToken token)
    {
        using var response = await ReleaseClient.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        long? length = response.Content.Headers.ContentLength;
        long received = 0;
        int lastPercent = -1;
        byte[] buffer = new byte[81920];
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: buffer.Length, useAsync: true);
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            received += read;
            if (length is > 0)
            {
                int percent = (int)Math.Min(received * 100.0 / length.Value, 99);
                if (percent != lastPercent)
                {
                    progress.Report(percent);
                    lastPercent = percent;
                }
            }
        }
        if (received == 0 || (length is not null && received != length))
            throw new IOException("发行文件不完整。");
    }

    private static void DeleteStagingFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not clean up the video tool staging file: {0}", error.Message);
        }
    }

    private sealed record ToolRelease(string Address, string Sha256);

    private static ToolRelease FfmpegRelease()
    {
        const string windows = "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-11-30-12-45/ffmpeg-n9.1-7-gb19b76de55-";
        const string unix = "https://ffmpeg.martin-riedl.de/download/";
        var architecture = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsWindows() && architecture == Architecture.X64)
            return new(windows + "win64-gpl-9.1.zip", "9eed0a1d7afe36f2ecb44c03104a545c62ef87cc017f7d862ea18bffe0204a14");
        if (OperatingSystem.IsWindows() && architecture == Architecture.Arm64)
            return new(windows + "winarm64-gpl-9.1.zip", "aacf1a4bb73a3da118361d0a7e02dc9a3ebbd805b9218994b1a1cfad2579b73f");
        if (OperatingSystem.IsMacOS() && architecture == Architecture.X64)
            return new(unix + "macos/amd64/1795212433_9.1/ffmpeg.zip", "35b3d82cccc2c1d644d49d15f5e57eb913a08ef68f798042c90eecec62c51f1e");
        if (OperatingSystem.IsMacOS() && architecture == Architecture.Arm64)
            return new(unix + "macos/arm64/1795207104_9.1/ffmpeg.zip", "1f66e9a690a7f1c9e60b012379f8869c11818d1797f45b21dbb2f2564ba61ae1");
        if (OperatingSystem.IsLinux() && architecture == Architecture.X64)
            return new(unix + "linux/amd64/1795205506_9.1/ffmpeg.zip", "707d4fa675932cc310e39e1506ac9224049786119689e345fed1c453a8a0896e");
        if (OperatingSystem.IsLinux() && architecture == Architecture.Arm64)
            return new(unix + "linux/arm64/1795204341_9.1/ffmpeg.zip", "e42242dd20b01cf9fe6cff1902b6e5e72be07c2b551d95abc8f332cdb0ff7d86");
        throw new IOException("当前平台无法自动安装 FFmpeg，请安装 FFmpeg 并加入 PATH。");
    }

    private static ToolRelease YtDlpRelease()
    {
        string asset = YtDlpReleaseAsset();
        string digest = asset switch
        {
            "yt-dlp.exe" => "622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c",
            "yt-dlp_x86.exe" => "7761097c234a9b21126dcc586e22c563680978223a94b401cc6fe71eca02463c",
            "yt-dlp_arm64.exe" => "9bb324203d02970b70dab6c9f6a48bd5ff185db7859d562cdacd1dc655ccb72a",
            "yt-dlp_macos" => "57654854886d0398a798895aadf5173e2749fbb5e249b9f3728022ab376e11fb",
            "yt-dlp_linux" => "249ddb058234276bc449b9cd9492aad9f133bda5923c61a9e39983ae114ef17d",
            "yt-dlp_linux_aarch64" => "fb847a2e4a9ddc8cf5fcfb4bb7f42ba8969ecf72068def0278074f9d300bd13c",
            "yt-dlp_musllinux" => "2c8e854c85f713bee8fa654ba40f39952f0885d9581b90fe7c911ffa56ee2366",
            "yt-dlp_musllinux_aarch64" => "af5ea01471dc4ba7df0093ab089c27c156fc2ee9d0210e2bb3a498c13b44f16b",
            _ => throw UnsupportedPlatform()
        };
        return new($"https://github.com/yt-dlp/yt-dlp/releases/download/2026.11.23/{asset}", digest);
    }

    private static string YtDlpReleaseAsset()
    {
        var architecture = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsWindows())
            return architecture switch
            {
                Architecture.X64 => "yt-dlp.exe",
                Architecture.X86 => "yt-dlp_x86.exe",
                Architecture.Arm64 => "yt-dlp_arm64.exe",
                _ => throw UnsupportedPlatform()
            };
        if (OperatingSystem.IsMacOS())
            return "yt-dlp_macos";
        if (OperatingSystem.IsLinux() && architecture is Architecture.X64 or Architecture.Arm64)
        {
            string platform = RuntimeInformation.RuntimeIdentifier.Contains("-musl-", StringComparison.Ordinal) ? "musllinux" : "linux";
            return architecture == Architecture.Arm64 ? $"yt-dlp_{platform}_aarch64" : $"yt-dlp_{platform}";
        }
        throw UnsupportedPlatform();
    }

    private static IOException UnsupportedPlatform() => new("当前平台无法自动安装 yt-dlp，请手动安装并加入 PATH。");

    public static async Task<OpeningVideo[]> SearchAsync(string ytDlp, OpeningVideoSource source, string originalTitle, string? query,
        CancellationToken cancellationToken)
    {
        string term = CleanSearchTerm(query ?? originalTitle);
        if (term.Length == 0)
            return [];

        bool bilibili = source == OpeningVideoSource.Bilibili;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(bilibili ? 75 : 35));
        var token = timeout.Token;
        var downloader = new YoutubeDL { YoutubeDLPath = ytDlp };
        var options = Options();
        options.NoPlaylist = bilibili;
        if (bilibili && query is not null && ParseBilibiliVideoAddress(term) is { } address)
        {
            var result = await downloader.RunVideoDataFetch(address, token, flat: false, overrideOptions: options).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Success && ToCandidate(source, result.Data) is { } candidate)
                return [candidate];

            Trace.TraceWarning("bilibili video lookup: {0}", string.Join(Environment.NewLine, result.ErrorOutput));
            if (HasBilibiliHttp412(result.ErrorOutput))
                throw new BilibiliSearchRejectedException(canOpenWebSearch: false);
            throw new IOException("无法读取此 bilibili 视频，请确认链接有效且视频可公开播放。");
        }

        if (bilibili)
        {
            options.IgnoreErrors = true;
            options.SleepRequests = 1;
        }
        string prefix = bilibili ? "bilisearch5" : "ytsearch5";
        string[] terms = query is not null ? [term] : bilibili ? [$"{term} OP"] : [$"{term} OP", $"{term} オープニング"];
        // Flat bilibili search entries only contain the URL and av ID.
        for (int attempt = 0; ; attempt++)
        {
            var results = await Task.WhenAll(terms.Select(keywords =>
                downloader.RunVideoDataFetch($"{prefix}:{keywords}", token, flat: !bilibili, overrideOptions: options))).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            var candidates = results.Where(result => result.Success || bilibili).SelectMany(result => result.Data?.Entries ?? [])
                .Select(entry => ToCandidate(source, entry)).OfType<OpeningVideo>().DistinctBy(video => video.Id).ToArray();
            string[] errors = [.. results.SelectMany(result => result.ErrorOutput)];
            if (candidates.Length > 0 || (results.Any(result => result.Success && result.Data?.Entries is not null)
                                           && !errors.Any(error => error.StartsWith("ERROR:", StringComparison.Ordinal))))
            {
                if (query is null)
                {
                    string titleKey = MatchKey(term);
                    return [.. candidates.OrderByDescending(video => Relevance(titleKey, video.Title)).Take(5)];
                }
                return [.. candidates.Take(5)];
            }

            bool rejected = bilibili && HasBilibiliHttp412(errors);
            if (rejected && attempt == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                continue;
            }

            Trace.TraceWarning("{0} OP search: {1}", source, string.Join(Environment.NewLine, errors));
            if (rejected)
                throw new BilibiliSearchRejectedException(canOpenWebSearch: true);
            throw new IOException($"无法读取 {source} 搜索结果，请检查网络或更新 yt-dlp 后重试。");
        }
    }

    private static bool HasBilibiliHttp412(string[] errors) =>
        errors.Any(error => error.Contains("HTTP Error 412", StringComparison.OrdinalIgnoreCase));

    internal static string BilibiliAddress(string id) =>
        $"https://www.bilibili.com/video/{id.Replace("_p", "?p=", StringComparison.Ordinal)}";

    private static string? ParseBilibiliVideoAddress(string input)
    {
        if (BilibiliVideoId().IsMatch(input))
            return BilibiliAddress(input);

        if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || !ScraperHttp.IsWebAddress(url) || !url.IsDefaultPort
            || url.Host is not ("www.bilibili.com" or "bilibili.com" or "m.bilibili.com")
            || url.AbsolutePath.Trim('/').Split('/') is not ["video", var id] || !BilibiliVideoId().IsMatch(id))
            return null;

        var part = url.Query.TrimStart('?').Split('&').FirstOrDefault(item => item.StartsWith("p=", StringComparison.Ordinal));
        return part is not null && int.TryParse(part.AsSpan(2), out int page) && page > 0 && !id.Contains("_p", StringComparison.Ordinal)
            ? BilibiliAddress($"{id}_p{page}") : BilibiliAddress(id);
    }

    private static OpeningVideo? ToCandidate(OpeningVideoSource source, VideoData? entry)
    {
        if (entry?.ID is not { } id || !IsVideoId(source, id) || string.IsNullOrWhiteSpace(entry.Title))
            return null;

        string duration = entry.Duration is > 0 and <= 86400 ? TimeSpan.FromSeconds(entry.Duration.Value).ToString(@"h\:mm\:ss") : "—";
        if (source == OpeningVideoSource.YouTube)
            return new(source, id, entry.Title, entry.Channel ?? entry.Uploader ?? "—", duration,
                new Uri($"https://i.ytimg.com/vi/{id}/mqdefault.jpg"), NeedsFfmpeg: false);

        Uri? thumbnail = Uri.TryCreate(entry.Thumbnail, UriKind.Absolute, out var url) && IsBilibiliImage(url)
            ? new UriBuilder(url) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri : null;
        bool hasCombinedMp4 = entry.Formats?.Any(format => format.Extension == "mp4"
            && format.VideoCodec is { Length: > 0 } and not "none"
            && format.AudioCodec is { Length: > 0 } and not "none") == true;
        return new(source, id, entry.Title, entry.Uploader ?? entry.Channel ?? "—", duration, thumbnail, NeedsFfmpeg: !hasCombinedMp4);
    }

    // YoutubeDLSharp quotes each URL argument without escaping embedded quotes.
    private static string CleanSearchTerm(string value) =>
        string.Concat(value.Select(c => c == '"' || char.IsControl(c) ? ' ' : c)).Trim();

    private static bool IsBilibiliImage(Uri uri) => ScraperHttp.IsWebAddress(uri) && uri.IsDefaultPort
        && uri.Host is "i0.hdslb.com" or "i1.hdslb.com" or "i2.hdslb.com";

    public static Task<byte[]> DownloadThumbnailAsync(OpeningVideo video, CancellationToken cancellationToken)
    {
        if (video.Thumbnail is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } thumbnail
            || (video.Source == OpeningVideoSource.Bilibili ? !IsBilibiliImage(thumbnail) : thumbnail.Host != "i.ytimg.com"))
            throw new ArgumentException("视频封面地址无效。", nameof(video));

        return ScraperHttp.DownloadImageAsync(ScraperHttp.Client, thumbnail, original: false, cancellationToken,
            video.Source == OpeningVideoSource.Bilibili ? address => address.Scheme == "https" && IsBilibiliImage(address) : null);
    }

    /// <summary>下载成功时返回暂存的 MP4 路径。入库和暂存目录清理由调用方管理。</summary>
    public static async Task<string> DownloadAsync(string ytDlp, string? ffmpeg, OpeningVideo video, string stagingDirectory,
        IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        if (!IsVideoId(video.Source, video.Id))
            throw new ArgumentException("视频编号无效。", nameof(video));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var options = Options();
        options.NoPlaylist = true;
        options.FfmpegLocation = ffmpeg;
        options.Format = ffmpeg is null ? "b[ext=mp4]" : "bv[ext=mp4]+ba[ext=m4a]/b[ext=mp4]";
        options.MergeOutputFormat = DownloadMergeFormat.Mp4;
        options.Output = Path.Combine(stagingDirectory, "opening.%(ext)s");
        options.Downloader = "m3u8:native";
        options.DownloaderArgs = "ffmpeg:-nostats -loglevel 0";
        options.NoOverwrites = true;
        options.Progress = true;

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(ytDlp)
        {
            Arguments = $"{options} --continue --part --newline --progress-template \"download:op-progress:%(progress._percent_str)s\" -- \"{video.Address}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        timeout.Token.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new IOException("无法启动 yt-dlp。");

        // The desktop exit handler cancels synchronously and may quit before an async continuation runs.
        using var stop = timeout.Token.UnsafeRegister(static state => StopOpeningVideoProcess((Process)state!), process);
        var errorsTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var outputTask = ReadOpeningVideoProgressAsync(process.StandardOutput, ffmpeg is null ? progress : null);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await Task.WhenAll(outputTask, errorsTask).ConfigureAwait(false);
        }

        timeout.Token.ThrowIfCancellationRequested();
        string path = Path.Combine(stagingDirectory, "opening.mp4");
        if (process.ExitCode == 0 && File.Exists(path) && new FileInfo(path).Length != 0)
            return path;

        string errors = await errorsTask.ConfigureAwait(false);
        Trace.TraceWarning("{0} OP download: {1}", video.Source, errors);
        throw new IOException(DescribeDownloadFailure(errors, video.Source == OpeningVideoSource.Bilibili));
    }

    private static void StopOpeningVideoProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or AggregateException)
        {
            Trace.TraceWarning($"Could not stop yt-dlp: {error.Message}");
        }
    }

    // yt-dlp writes verbose English diagnostics; the notification shows one short Chinese sentence.
    private static string DescribeDownloadFailure(string errors, bool bilibili)
    {
        if (bilibili && HasBilibiliHttp412([errors]))
            return "Bilibili 拒绝下载请求（HTTP 412），请稍后重试或更新 yt-dlp";

        string text = errors.ToLowerInvariant();
        if (Mentions(text, "sign in to confirm", "not a bot", "--cookies"))
            return "YouTube 要求登录验证，需要为 yt-dlp 配置 cookies";
        if (Mentions(text, "members-only", "members only", "join this channel"))
            return "视频仅限会员观看，无法下载";
        if (Mentions(text, "age-restricted", "confirm your age", "inappropriate for some users"))
            return "视频有年龄限制，需要登录后才能下载";
        if (Mentions(text, "private video", "video unavailable", "has been removed", "no longer available"))
            return "视频不可用或已被删除";
        if (Mentions(text, "not available in your country", "geo-restricted", "geo restricted"))
            return "视频在当前地区不可用";
        if (Mentions(text, "requested format is not available"))
            return "没有符合要求的视频格式，可能缺少 ffmpeg 或来源画质受限";
        if (Mentions(text, "http error 401", "http error 403", "http error 404"))
            return "视频地址返回错误（401/403/404），可能已删除或需要登录";
        if (Mentions(text, "timed out", "timeout", "connection reset", "temporary failure", "getaddrinfo"))
            return "网络超时或连接中断，请检查网络后重试";
        if (Mentions(text, "ffmpeg"))
            return "音视频合并失败，请确认 ffmpeg 可用";

        return bilibili ? "Bilibili 下载失败，请确认视频可公开播放" : "YouTube 下载失败，请确认视频可公开播放，且近期没有频繁下载";
    }

    private static bool Mentions(string text, params string[] needles) =>
        needles.Any(needle => text.Contains(needle, StringComparison.Ordinal));

    private static async Task ReadOpeningVideoProgressAsync(StreamReader output, IProgress<DownloadProgress>? progress)
    {
        const string prefix = "op-progress:";
        while (await output.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (progress is null || !line.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var percent = line.AsSpan(prefix.Length).Trim().TrimEnd('%');
            if (float.TryParse(percent, CultureInfo.InvariantCulture, out float value))
                progress.Report(new DownloadProgress(DownloadState.Downloading, progress: value / 100));
        }
    }

    private static bool IsVideoId(OpeningVideoSource source, string id) => source == OpeningVideoSource.Bilibili
        ? BilibiliVideoId().IsMatch(id) : VideoId().IsMatch(id);

    [GeneratedRegex(@"\ABV[A-Za-z0-9]{10}(?:_p[1-9][0-9]*)?\z")]
    private static partial Regex BilibiliVideoId();

    private static string ToolFileName(string name) => OperatingSystem.IsWindows() ? $"{name}.exe" : name;

    private static string? FindTool(string name)
    {
        string executable = ToolFileName(name);
        string bundled = Path.Combine(AppContext.BaseDirectory, executable);
        if (File.Exists(bundled))
            return bundled;

        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory))
                continue;
            string path = Path.Combine(directory, executable);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static OptionSet Options()
    {
        var options = new OptionSet { IgnoreConfig = true, Encoding = "utf-8", SocketTimeout = 10, Retries = 1 };
        if (FindTool("deno") is { } deno)
            options.JsRuntimes = $"deno:{deno}";
        else if (FindTool("node") is { } node)
            options.JsRuntimes = $"node:{node}";
        return options;
    }

    private static int Relevance(string titleKey, string videoTitle)
    {
        string normalized = videoTitle.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        int titleMatch = titleKey.Length > 0 && MatchKey(normalized).Contains(titleKey, StringComparison.Ordinal) ? 2 : 0;
        return titleMatch + (OpeningTerm().IsMatch(normalized) ? 1 : 0);
    }

    private static string MatchKey(string title) =>
        string.Concat(title.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Where(char.IsLetterOrDigit));

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z")]
    private static partial Regex VideoId();

    [GeneratedRegex(@"(?<![A-Z0-9])(?:OP|OPENING)(?![A-Z0-9])|オープニング|主題歌")]
    private static partial Regex OpeningTerm();
}
