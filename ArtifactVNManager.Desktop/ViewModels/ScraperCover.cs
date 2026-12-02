using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

internal static class ScraperCover
{
    internal static async Task<(byte[] Bytes, Bitmap Preview)?> LoadAsync(IMetadataScraper scraper, ScrapedGame game,
        int width, CancellationToken token, Action<Uri, string, Exception>? failed = null)
    {
        foreach (var (address, original) in Addresses(game))
        {
            string stage = "下载";
            try
            {
                byte[] bytes = await scraper.DownloadImageAsync(address, original, token).ConfigureAwait(false);
                stage = "解码";
                var preview = await DecodeAsync(bytes, width, token).ConfigureAwait(false);
                return (bytes, preview);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or ArgumentException
                                              or InvalidOperationException or NotSupportedException
                                          || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                failed?.Invoke(address, stage, error);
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

    private static IEnumerable<(Uri Address, bool Original)> Addresses(ScrapedGame game)
    {
        if (game.CoverThumbnail is { } thumbnail && thumbnail != game.CoverOriginal)
            yield return (thumbnail, false);
        if (game.CoverOriginal is { } original)
            yield return (original, true);
        if (game.Details is { } details)
        {
            if (details.AlternateCoverThumbnail is { } alternate && alternate != details.AlternateCoverOriginal)
                yield return (alternate, false);
            if (details.AlternateCoverOriginal is { } alternateOriginal)
                yield return (alternateOriginal, true);
        }
    }
}
