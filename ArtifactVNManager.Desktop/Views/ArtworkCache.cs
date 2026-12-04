using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace ArtifactVNManager.Views;

/// LRU of decoded bitmaps with lease counting. Entries are shared by several controls, so a bitmap
/// is only disposed once it has been evicted and every lease handed out was returned.
internal sealed class ArtworkCache(int capacity, long maxCachedPixels)
{
    private readonly object _gate = new();
    private readonly Dictionary<object, LinkedListNode<Entry>> _entries = new();
    private readonly LinkedList<Entry> _recent = new();

    public Lease? TryGetReady(string path, int width)
    {
        lock (_gate)
        {
            for (var node = _recent.First; node is not null; node = node.Next)
            {
                var entry = node.Value;
                if (entry.CacheKey is not Key key || key.Path != path || key.Width != width
                    || !entry.Load.IsCompletedSuccessfully || entry.Load.Result is not { } bitmap
                    || !FitsCache(bitmap))
                    continue;

                Touch(node);
                entry.Leases++;
                return new Lease(this, entry, bitmap);
            }
        }

        return null;
    }

    public Lease? TryGetPreview(Delegate loader, int width)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue((loader, width), out var node))
                return null;

            Touch(node);
            node.Value.Leases++;
            return new Lease(this, node.Value, node.Value.Load.Result!);
        }
    }

    public Lease KeepPreview(Delegate loader, int width, Bitmap bitmap)
    {
        var key = (loader, width);
        var entry = new Entry(key, Task.FromResult<Bitmap?>(bitmap)) { Leases = 1, IsCached = false };
        if (!FitsCache(bitmap))
            return new Lease(this, entry, bitmap);

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var previous))
                Evict(previous);
            Cache(entry);
        }

        return new Lease(this, entry, bitmap);
    }

    public void Clear()
    {
        lock (_gate)
            while (_recent.Last is { } node)
                Evict(node);
    }

    public async Task<Lease?> GetAsync(string path, int width, Func<string, int, Bitmap?>? decode = null)
    {
        var key = await Task.Run(() => ReadKey(path, width)).ConfigureAwait(false);
        if (key is null)
            return null;

        var imageDecoder = decode ?? ((file, pixelWidth) => LocalArtwork.Decode(file, pixelWidth));
        LinkedListNode<Entry> node;
        lock (_gate)
        {
            if (_entries.TryGetValue(key.Value, out var current))
            {
                node = current;
                Touch(node);
            }
            else
            {
                node = Cache(new Entry(key.Value, Task.Run(() => imageDecoder(path, width))));
            }

            node.Value.Leases++;
        }

        try
        {
            var bitmap = await node.Value.Load.ConfigureAwait(false);
            // 空结果留待下次重试。超出缓存上限的位图立即移出 LRU，本次租用仍然有效。
            if (bitmap is null || !FitsCache(bitmap))
            {
                lock (_gate)
                    Evict(node);
            }

            if (bitmap is not null)
                return new Lease(this, node.Value, bitmap);
        }
        catch
        {
            lock (_gate)
                Evict(node);
            Release(node.Value);
            throw;
        }

        Release(node.Value);
        return null;
    }

    private bool FitsCache(Bitmap bitmap) => (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height <= maxCachedPixels;

    private LinkedListNode<Entry> Cache(Entry entry)
    {
        entry.IsCached = true;
        var node = _recent.AddFirst(entry);
        _entries.Add(entry.CacheKey, node);
        if (_recent.Count > capacity)
            Evict(_recent.Last!);
        return node;
    }

    private void Touch(LinkedListNode<Entry> node)
    {
        _recent.Remove(node);
        _recent.AddFirst(node);
    }

    private static Key? ReadKey(string path, int width)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new Key(path, width, file.LastWriteTimeUtc, file.Length) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private void Evict(LinkedListNode<Entry> node)
    {
        if (node.List is null)
            return;
        _recent.Remove(node);
        _entries.Remove(node.Value.CacheKey);
        node.Value.IsCached = false;
        DisposeIfUnused(node.Value);
    }

    private void Release(Entry entry)
    {
        lock (_gate)
        {
            entry.Leases--;
            DisposeIfUnused(entry);
        }
    }

    private void DisposeIfUnused(Entry entry)
    {
        if (!entry.IsCached && entry.Leases == 0 && entry.Load.IsCompletedSuccessfully)
            entry.Load.Result?.Dispose();
    }

    public readonly record struct Key(string Path, int Width, DateTime Modified, long Length);

    public sealed record Entry(object CacheKey, Task<Bitmap?> Load)
    {
        public int Leases { get; set; }
        public bool IsCached { get; set; } = true;
    }

    public sealed class Lease(ArtworkCache owner, Entry entry, Bitmap bitmap) : IDisposable
    {
        private Entry? _entry = entry;

        public Bitmap Bitmap { get; } = bitmap;

        public void Dispose()
        {
            if (_entry is not { } released)
                return;
            _entry = null;
            owner.Release(released);
        }
    }
}
