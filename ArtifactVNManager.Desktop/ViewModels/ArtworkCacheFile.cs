using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace ArtifactVNManager.ViewModels;

internal static class ArtworkCacheFile
{
    internal static byte[] EncodePng(byte[] content)
    {
        using var source = new MemoryStream(content, writable: false);
        using var bitmap = new Bitmap(source);
        return EncodePng(content, bitmap);
    }

    internal static byte[] EncodePng(byte[] content, Bitmap bitmap)
    {
        ReadOnlySpan<byte> pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (content.AsSpan().StartsWith(pngSignature))
            return content;

        using var png = new MemoryStream();
        bitmap.Save(png, PngBitmapEncoderOptions.Default);
        return png.ToArray();
    }

    internal static async Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken,
        Action<Action>? commit = null)
    {
        string staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(staging, content, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // 先写完同目录临时文件，再发布缓存路径，避免解码器读到半写入的 PNG。
            void Publish() => File.Move(staging, path, overwrite: true);
            if (commit is null)
                Publish();
            else
                commit(Publish);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
