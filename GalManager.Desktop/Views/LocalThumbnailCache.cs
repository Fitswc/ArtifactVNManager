using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace GalManager.Views;

internal static class LocalThumbnailCache
{
    private const int Capacity = 64;
    private const long MaxCachedPixelsPerImage = 512_000;
    private static readonly object Gate = new();
    private static readonly Dictionary<ThumbnailKey, LinkedListNode<Entry>> Entries = new();
    private static readonly LinkedList<Entry> Recent = new();

    public static Lease? TryGetReady(string path, int width)
    {
        lock (Gate)
        {
            for (var node = Recent.First; node is not null; node = node.Next)
            {
                var entry = node.Value;
                if (entry.Key.Path != path || entry.Key.Width != width
                    || !entry.Load.IsCompletedSuccessfully || entry.Load.Result is not { } bitmap
                    || (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height > MaxCachedPixelsPerImage)
                    continue;

                Recent.Remove(node);
                Recent.AddFirst(node);
                entry.Leases++;
                return new Lease(entry, bitmap);
            }
        }
        return null;
    }

    public static async Task<Lease?> GetAsync(string path, int width)
    {
        var key = await Task.Run(() => ReadKey(path, width));
        if (key is null)
            return null;

        LinkedListNode<Entry> node;
        lock (Gate)
        {
            if (Entries.TryGetValue(key.Value, out var current))
            {
                node = current;
                Recent.Remove(node);
                Recent.AddFirst(node);
            }
            else
            {
                node = Recent.AddFirst(new Entry(key.Value, Task.Run(() => LocalArtwork.Decode(path, width))));
                Entries.Add(key.Value, node);
                if (Recent.Count > Capacity)
                    Evict(Recent.Last!);
            }
            node.Value.Leases++;
        }

        try
        {
            var bitmap = await node.Value.Load;
            if (bitmap is not null && (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height <= MaxCachedPixelsPerImage)
                return new Lease(node.Value, bitmap);

            lock (Gate)
                Evict(node);
            if (bitmap is not null)
                return new Lease(node.Value, bitmap);
        }
        catch
        {
            lock (Gate)
                Evict(node);
            Release(node.Value);
            throw;
        }

        Release(node.Value);
        return null;
    }

    private static ThumbnailKey? ReadKey(string path, int width)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new(path, width, file.LastWriteTimeUtc, file.Length) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static void Evict(LinkedListNode<Entry> node)
    {
        if (node.List is null)
            return;
        Recent.Remove(node);
        Entries.Remove(node.Value.Key);
        node.Value.IsCached = false;
        DisposeIfUnused(node.Value);
    }

    private static void Release(Entry entry)
    {
        lock (Gate)
        {
            entry.Leases--;
            DisposeIfUnused(entry);
        }
    }

    private static void DisposeIfUnused(Entry entry)
    {
        if (!entry.IsCached && entry.Leases == 0 && entry.Load.IsCompletedSuccessfully)
            entry.Load.Result?.Dispose();
    }

    internal readonly record struct ThumbnailKey(string Path, int Width, DateTime Modified, long Length);

    internal sealed record Entry(ThumbnailKey Key, Task<Bitmap?> Load)
    {
        public int Leases { get; set; }
        public bool IsCached { get; set; } = true;
    }

    internal sealed class Lease(Entry entry, Bitmap bitmap) : IDisposable
    {
        private Entry? _entry = entry;
        public Bitmap Bitmap { get; } = bitmap;

        public void Dispose()
        {
            if (_entry is { } owner)
            {
                _entry = null;
                Release(owner);
            }
        }
    }
}
