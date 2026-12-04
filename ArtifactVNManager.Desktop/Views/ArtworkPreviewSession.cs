using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

internal sealed class ArtworkPreviewSession(CancellationToken lifetime)
{
    private readonly ConcurrentDictionary<object, Entry> _entries = new();
    private readonly DownloadSlots _downloads = new(3);

    public ArtworkCache Bitmaps { get; } = new(capacity: 48, maxCachedPixels: 256_000);

    public Func<int, CancellationTokenSource, Task<Bitmap?>> GetLoader(MainViewModel library, IMetadataScraper source, Uri address) =>
        GetLoader((source, address, false), token => DownloadScraperAsync(library, source, address, false, token));

    public Func<int, CancellationTokenSource, Task<Bitmap?>> GetLoader(object key, Func<CancellationToken, Task<byte[]>> download) =>
        GetEntry(key, download).LoadAsync;

    public Task<byte[]> GetBytesAsync(IMetadataScraper source, ScraperCoverSource image, CancellationToken wait) =>
        GetEntry((source, image.Address, image.Original), token => source.DownloadImageAsync(image.Address, image.Original, token))
            .ReadAsync(wait);

    public void Clear()
    {
        _entries.Clear();
        Bitmaps.Clear();
    }

    private Entry GetEntry(object key, Func<CancellationToken, Task<byte[]>> download) =>
        _entries.GetOrAdd(key, _ => new Entry(() => StartDownload(download), lifetime));

    private Task<byte[]> StartDownload(Func<CancellationToken, Task<byte[]>> download)
    {
        var task = Task.Run(() => _downloads.RunAsync(() => download(lifetime), lifetime), lifetime);
        // The last row may stop waiting before the request fails.
        _ = task.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private static async Task<byte[]> DownloadScraperAsync(MainViewModel library, IMetadataScraper source, Uri address,
        bool original, CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        return await library.DownloadScraperImageAsync(source, address, original, request, showActivity: false)
            .ConfigureAwait(false);
    }

    private sealed class Entry(Func<Task<byte[]>> download, CancellationToken lifetime)
    {
        // Each view can stop waiting while a single download continues for the session.
        private readonly Lazy<Task<byte[]>> _bytes = new(download);

        public Task<byte[]> ReadAsync(CancellationToken wait)
        {
            wait.ThrowIfCancellationRequested();
            lifetime.ThrowIfCancellationRequested();
            return _bytes.Value.WaitAsync(wait);
        }

        public async Task<Bitmap?> LoadAsync(int width, CancellationTokenSource request)
        {
            using var preview = CancellationTokenSource.CreateLinkedTokenSource(lifetime, request.Token);
            var token = preview.Token;
            await Task.Delay(60, token).ConfigureAwait(false);
            byte[] bytes = await ReadAsync(token).ConfigureAwait(false);
            var bitmap = await ScraperCover.DecodeAsync(bytes, width, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested)
                return bitmap;
            bitmap.Dispose();
            return null;
        }
    }
}
