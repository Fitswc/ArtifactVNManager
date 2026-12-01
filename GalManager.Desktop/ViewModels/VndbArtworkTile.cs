using System;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Infrastructure.Metadata;

namespace GalManager.ViewModels;

public sealed class VndbArtworkTile(VndbArtwork artwork, Func<Uri, CancellationToken, Task<byte[]>> download)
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

    internal Task<byte[]> DownloadAsync(CancellationToken cancellationToken) =>
        download(Artwork.Thumbnail, cancellationToken);
}
