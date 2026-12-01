using System;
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
using GalManager.Infrastructure.Data;
using GalManager.Infrastructure.Metadata;
using GalManager.Views;

namespace GalManager.ViewModels;

internal sealed class VndbArtworkStore(GameRepository repository, VndbScraper scraper)
{
    private readonly SemaphoreSlim _downloads = new(1);
    private readonly Dictionary<string, long> _failedAt = new(StringComparer.Ordinal);

    internal LocalVndbArtwork GetLocal(string gameId, string vndbId) => Read(gameId, repository.VndbArtworkDirectory(gameId, vndbId));

    internal async Task<LocalVndbArtwork> GetAsync(string gameId, string vndbId, CancellationToken cancellationToken,
        Func<IDisposable>? beginDownload = null)
    {
        string folder = repository.VndbArtworkDirectory(gameId, vndbId);
        string complete = Path.Combine(folder, "complete");
        if (File.Exists(complete))
            return await Task.Run(() => Read(gameId, folder), cancellationToken);

        await _downloads.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(complete) || _failedAt.TryGetValue(folder, out long failedAt)
                && Stopwatch.GetElapsedTime(failedAt) < TimeSpan.FromMinutes(1))
                return await Task.Run(() => Read(gameId, folder), cancellationToken);

            using var activity = beginDownload?.Invoke();
            return await Task.Run(() => DownloadAsync(gameId, vndbId, folder, complete, cancellationToken), cancellationToken);
        }
        finally
        {
            _downloads.Release();
        }
    }

    private async Task<LocalVndbArtwork> DownloadAsync(string gameId, string vndbId, string folder, string complete,
        CancellationToken cancellationToken)
    {
        if (!repository.TryCreateVndbArtworkDirectory(gameId, vndbId))
            return new LocalVndbArtwork([], null);
        var gallery = await scraper.GetSafeGalleryAsync(vndbId, cancellationToken).ConfigureAwait(false);
        bool incomplete = gallery.IsIncomplete;
        foreach (var artwork in gallery.Images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var address = artwork.Original ?? artwork.Thumbnail;
            string key = ImageKey(address.AbsoluteUri);
            string landscape = Path.Combine(folder, $"landscape-{key}.img");
            string other = Path.Combine(folder, $"artwork-{key}.img");
            string cover = Path.Combine(folder, $"cover-{key}.img");

            try
            {
                if (artwork.IsCover && !File.Exists(cover))
                {
                    string legacy = File.Exists(landscape) ? landscape : other;
                    if (File.Exists(legacy))
                        File.Move(legacy, cover);
                }
                if (File.Exists(cover) || File.Exists(landscape) || File.Exists(other))
                    continue;

                byte[] bytes = await scraper.DownloadImageAsync(address, original: artwork.Original is not null,
                    cancellationToken).ConfigureAwait(false);
                if (!Directory.Exists(folder))
                    return new LocalVndbArtwork([], null);
                using var stream = new MemoryStream(bytes, writable: false);
                using var image = Bitmap.DecodeToWidth(stream, 160);
                string path = artwork.IsCover ? cover : image.PixelSize.Width > image.PixelSize.Height ? landscape : other;
                await WriteAsync(path, bytes,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
                                              or ArgumentException or NotSupportedException
                                          || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                incomplete = true;
                Trace.TraceWarning($"Could not save VNDB artwork {vndbId}: {error.Message}");
            }
        }

        if (!Directory.Exists(folder))
            return new LocalVndbArtwork([], null);

        var result = Read(gameId, folder);
        if (result.Home is { } home && !File.Exists(Path.Combine(folder, "home.txt")))
            await WriteAsync(Path.Combine(folder, "home.txt"), Encoding.UTF8.GetBytes(Path.GetFileName(home)),
                cancellationToken).ConfigureAwait(false);

        if (incomplete)
            _failedAt[folder] = Stopwatch.GetTimestamp();
        else
        {
            await WriteAsync(complete, [], cancellationToken).ConfigureAwait(false);
            _failedAt.Remove(folder);
        }
        return result;
    }

    private LocalVndbArtwork Read(string gameId, string folder)
    {
        if (!Directory.Exists(folder))
            return new([], null);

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
        string? portraitCover = null;
        double closestFit = double.PositiveInfinity;
        foreach (string path in Directory.EnumerateFiles(folder, "*.img").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            int separator = name.IndexOf('-');
            if (separator < 0)
                continue;
            if (!name.StartsWith("cover-", StringComparison.Ordinal) && !coverKeys.Contains(name[(separator + 1)..]))
            {
                files.Add(path);
                continue;
            }

            using var image = LocalArtwork.Decode(path, 160);
            if (image is null || image.PixelSize.Width >= image.PixelSize.Height)
                continue;
            double fit = Math.Abs((double)image.PixelSize.Width / image.PixelSize.Height - 0.72);
            if (fit >= closestFit)
                continue;
            closestFit = fit;
            portraitCover = path;
        }
        string marker = Path.Combine(folder, "home.txt");
        string? chosen = File.Exists(marker) ? File.ReadAllText(marker) : null;
        string[] landscapes = files.Where(file => Path.GetFileName(file).StartsWith("landscape-", StringComparison.Ordinal)).ToArray();
        var home = landscapes.FirstOrDefault(file => Path.GetFileName(file) == chosen)
            ?? landscapes.Order(StringComparer.Ordinal).FirstOrDefault();
        return new([.. files], home, portraitCover);
    }

    private static string ImageKey(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    private static async Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        string staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(staging, content, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}

internal sealed record LocalVndbArtwork(string[] Images, string? Home, string? PortraitCover = null);
