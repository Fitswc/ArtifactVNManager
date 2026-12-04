using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.Views;

namespace ArtifactVNManager.ViewModels;

internal sealed class VndbArtworkStore(GameRepository repository, VndbScraper scraper, DownloadSlots? downloads = null)
{
    private const string HomeMarker = "home-png.txt";
    internal const string CompleteMarker = "complete-png";
    // After a partial download the game is skipped for a while so a broken source is not hammered.
    internal static readonly TimeSpan FailureCooldown = TimeSpan.FromMinutes(1);
    private readonly DownloadSlots _downloads = downloads ?? new DownloadSlots(AppSettings.DefaultImageDownloadConcurrency);
    private readonly ConcurrentDictionary<string, long> _failedAt = new(StringComparer.Ordinal);

    internal LocalVndbArtwork GetLocal(string gameId, string vndbId, CancellationToken token) =>
        Read(gameId, repository.VndbArtworkDirectory(gameId, vndbId), token);

    /// <summary>Time left before a failed download may be retried; zero when it is free to try again.</summary>
    internal TimeSpan GetCooldownRemaining(string gameId, string vndbId) =>
        GetCooldownRemaining(repository.VndbArtworkDirectory(gameId, vndbId));

    internal void ClearCooldown(string gameId, string vndbId) =>
        _failedAt.TryRemove(repository.VndbArtworkDirectory(gameId, vndbId), out _);

    private TimeSpan GetCooldownRemaining(string folder)
    {
        if (!_failedAt.TryGetValue(folder, out long failedAt))
            return TimeSpan.Zero;

        var remaining = FailureCooldown - Stopwatch.GetElapsedTime(failedAt);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal async Task<LocalVndbArtwork> GetAsync(string gameId, string vndbId, CancellationToken cancellationToken,
        Action? imageDownloaded = null, Action<int>? imageTotal = null)
    {
        string folder = repository.VndbArtworkDirectory(gameId, vndbId);
        string complete = Path.Combine(folder, CompleteMarker);
        if (File.Exists(complete))
            return await Task.Run(() => Read(gameId, folder, cancellationToken), cancellationToken);

        // Inside a game lane the slot is already held, so the limit counts games, not files.
        bool ownLane = !ImageDownloadScope.IsAdmitted;
        if (ownLane)
            await _downloads.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(complete) || GetCooldownRemaining(folder) > TimeSpan.Zero)
                return await Task.Run(() => Read(gameId, folder, cancellationToken), cancellationToken);

            return await Task.Run(() => DownloadAsync(gameId, vndbId, folder, complete, cancellationToken,
                    imageDownloaded, imageTotal), cancellationToken);
        }
        finally
        {
            if (ownLane)
                _downloads.Release();
        }
    }

    private async Task<LocalVndbArtwork> DownloadAsync(string gameId, string vndbId, string folder, string complete,
        CancellationToken cancellationToken, Action? imageDownloaded = null, Action<int>? imageTotal = null)
    {
        if (!repository.TryCreateVndbArtworkDirectory(gameId, vndbId))
            return new LocalVndbArtwork([], null, IsComplete: true);
        var gallery = await scraper.GetSafeGalleryAsync(vndbId, cancellationToken).ConfigureAwait(false);
        bool incomplete = gallery.IsIncomplete;
        var excluded = repository.ReadExcludedVndbBackdropKeys(gameId, folder);

        // Resolve the skip rules once so the notification can show a total before the first download.
        var pending = new List<PendingArtwork>();
        foreach (var artwork in gallery.Images)
        {
            var address = artwork.Original ?? artwork.Thumbnail;
            string key = ImageKey(address.AbsoluteUri);
            if (excluded.Contains(key))
                continue;
            string landscape = Path.Combine(folder, $"landscape-{key}.png");
            string other = Path.Combine(folder, $"artwork-{key}.png");
            string cover = Path.Combine(folder, $"cover-{key}.png");

            try
            {
                if (artwork.IsCover && !File.Exists(cover))
                {
                    string legacy = File.Exists(landscape) ? landscape : other;
                    if (File.Exists(legacy))
                        repository.PublishVndbArtwork(gameId, folder, key, () => File.Move(legacy, cover));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not adopt the legacy VNDB cover {key}: {error.Message}");
            }

            if (File.Exists(cover) || File.Exists(landscape) || File.Exists(other))
                continue;

            pending.Add(new(key, address, artwork.Original is not null, artwork.IsCover, landscape, other, cover));
        }

        imageTotal?.Invoke(pending.Count);

        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                byte[] bytes = await scraper.DownloadImageAsync(item.Address, original: item.Original,
                    cancellationToken).ConfigureAwait(false);
                if (!Directory.Exists(folder))
                    return new LocalVndbArtwork([], null);
                using var stream = new MemoryStream(bytes, writable: false);
                using var image = new Bitmap(stream);
                string path = item.IsCover ? item.Cover
                    : image.PixelSize.Width > image.PixelSize.Height ? item.Landscape : item.Other;
                await ArtworkCacheFile.WriteAsync(path, ArtworkCacheFile.EncodePng(bytes, image), cancellationToken,
                    publish => repository.PublishVndbArtwork(gameId, folder, item.Key, publish)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
                                              or ArgumentException or NotSupportedException
                                          || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                incomplete = true;
                Trace.TraceWarning($"Could not save VNDB artwork {vndbId}: {error.Message}");
            }

            imageDownloaded?.Invoke();
        }

        if (!Directory.Exists(folder))
            return new LocalVndbArtwork([], null);

        var result = Read(gameId, folder, cancellationToken);
        // 保存选中的文件名，后续补图或重启时仍优先复用原来的主页背景。
        string homeMarker = Path.Combine(folder, HomeMarker);
        if (result.Home is { } home && !File.Exists(homeMarker))
            await ArtworkCacheFile.WriteAsync(homeMarker, Encoding.UTF8.GetBytes(Path.GetFileName(home)),
                cancellationToken).ConfigureAwait(false);

        if (incomplete)
            _failedAt[folder] = Stopwatch.GetTimestamp();
        else
        {
            await ArtworkCacheFile.WriteAsync(complete, [], cancellationToken).ConfigureAwait(false);
            _failedAt.TryRemove(folder, out _);
        }
        return result with { IsComplete = !incomplete };
    }

    private LocalVndbArtwork Read(string gameId, string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(folder))
            return new([], null);

        // 空图集也可能已下载完毕，用完成标记区分它与尚待重试的部分缓存。
        bool isComplete = File.Exists(Path.Combine(folder, CompleteMarker));
        var coverKeys = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (string url in repository.ReadScrapedCoverUrls(gameId))
                if (Uri.TryCreate(url, UriKind.Absolute, out var address))
                    coverKeys.Add(ImageKey(address.AbsoluteUri));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Trace.TraceWarning($"Could not identify the legacy VNDB cover for {gameId}: {error.Message}");
        }

        var files = new List<string>();
        var excluded = repository.ReadExcludedVndbBackdropKeys(gameId, folder);
        foreach (string path in Directory.EnumerateFiles(folder, "*.png").Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileNameWithoutExtension(path);
            int separator = name.IndexOf('-');
            if (separator < 0)
                continue;
            string key = name[(separator + 1)..];
            if (!name.StartsWith("cover-", StringComparison.Ordinal) && !coverKeys.Contains(key) && !excluded.Contains(key))
                files.Add(path);
        }
        string marker = Path.Combine(folder, HomeMarker);
        string? chosen = File.Exists(marker) ? File.ReadAllText(marker) : null;
        string[] landscapes = files.Where(file => Path.GetFileName(file).StartsWith("landscape-", StringComparison.Ordinal)).ToArray();
        var home = landscapes.FirstOrDefault(file => Path.GetFileName(file) == chosen)
            ?? landscapes.Order(StringComparer.Ordinal).FirstOrDefault();
        return new LocalVndbArtwork([.. files], home, isComplete);
    }

    private static string ImageKey(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
}

internal sealed record LocalVndbArtwork(string[] Images, string? Home, bool IsComplete = false);

internal sealed record PendingArtwork(string Key, Uri Address, bool Original, bool IsCover, string Landscape, string Other, string Cover);
