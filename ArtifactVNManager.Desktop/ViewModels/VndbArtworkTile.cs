using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.ViewModels;

public sealed class VndbArtworkTile(VndbArtwork artwork, Func<Uri, CancellationTokenSource, Task<byte[]>> download)
{
    internal VndbArtwork Artwork { get; } = artwork;

    public string Label => Artwork.ReleaseType switch
    {
        null => "游戏截图",
        "pkgfront" => "封套正面",
        "pkgback" => "封套背面",
        "pkgcontent" => "包装内含物",
        "pkgside" => "封套侧面",
        "pkgmed" => "发行介质",
        "dig" => "数字版图片",
        _ => "发行版图片"
    };

    public Func<int, CancellationTokenSource, Task<Bitmap?>> ThumbnailLoader { get; } = async (width, cancellation) =>
        await ScraperCover.DecodeAsync(await download(artwork.Thumbnail, cancellation), width, cancellation.Token);
}
