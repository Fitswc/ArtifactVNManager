using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

internal readonly record struct ScraperCoverSource(Uri Address, bool Original);

internal static class ScraperCover
{
    internal static async Task<(byte[] Bytes, Bitmap Preview, ScraperCoverSource Source)?> LoadAsync(IMetadataScraper scraper,
        ScrapedGame game, int width, CancellationToken token, Action<Uri, string, Exception>? failed = null,
        ScraperCoverSource? selected = null, bool preferOriginal = false,
        Func<ScraperCoverSource, CancellationToken, Task<byte[]>>? download = null)
    {
        // The picker previews a thumbnail; saving for the library passes preferOriginal so the stored
        // cover is the full-size artwork whenever the source publishes one.
        IEnumerable<ScraperCoverSource> sources = selected is { } exact && !preferOriginal
            ? [exact]
            : preferOriginal
                ? Addresses(game).OrderBy(source => source.Original ? 0 : 1)
                : Addresses(game);
        Func<ScraperCoverSource, CancellationToken, Task<byte[]>> fetch = download
            ?? ((source, cancellation) => scraper.DownloadImageAsync(source.Address, source.Original, cancellation));
        foreach (var source in sources)
        {
            string stage = "下载";
            try
            {
                byte[] bytes = await fetch(source, token).ConfigureAwait(false);
                stage = "解码";
                var preview = await DecodeAsync(bytes, width, token).ConfigureAwait(false);
                return (bytes, preview, source);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or ArgumentException
                                              or InvalidOperationException or NotSupportedException
                                          || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                failed?.Invoke(source.Address, stage, error);
                token.ThrowIfCancellationRequested();
            }
        }
        return null;
    }

    internal static Task<Bitmap> DecodeAsync(byte[] bytes, int width, CancellationToken token) => Task.Run(() =>
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return width > 0 ? Bitmap.DecodeToWidth(stream, width) : new Bitmap(stream);
    }, token);

    internal static bool HasAddress(ScrapedGame game) => Addresses(game).Any();

    internal static bool HasSameAddresses(ScrapedGame first, ScrapedGame second) => Addresses(first).SequenceEqual(Addresses(second));

    private static IEnumerable<ScraperCoverSource> Addresses(ScrapedGame game)
    {
        if (game.CoverThumbnail is { } thumbnail && thumbnail != game.CoverOriginal)
            yield return new(thumbnail, false);
        if (game.CoverOriginal is { } original)
            yield return new(original, true);
        if (game.Details is { } details)
        {
            if (details.AlternateCoverThumbnail is { } alternate && alternate != details.AlternateCoverOriginal)
                yield return new(alternate, false);
            if (details.AlternateCoverOriginal is { } alternateOriginal)
                yield return new(alternateOriginal, true);
        }
    }
}
