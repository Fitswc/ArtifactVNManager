using System.Threading.Tasks;

namespace ArtifactVNManager.Views;


/// Two shared bitmap caches: small covers/posters, and a tiny LRU for the large hero backdrops so
/// flipping between a few games does not re-decode them.

internal static class LocalThumbnailCache
{
    private static readonly ArtworkCache Thumbnails = new(capacity: 64, maxCachedPixels: 512_000);
    private static readonly ArtworkCache Artwork = new(capacity: 3, maxCachedPixels: 4_000_000);

    public static ArtworkCache.Lease? TryGetReady(string path, int width) => Thumbnails.TryGetReady(path, width);

    public static Task<ArtworkCache.Lease?> GetAsync(string path, int width) => Thumbnails.GetAsync(path, width);

    public static Task<ArtworkCache.Lease?> GetArtworkAsync(string path, int width) => Artwork.GetAsync(path, width);
}
