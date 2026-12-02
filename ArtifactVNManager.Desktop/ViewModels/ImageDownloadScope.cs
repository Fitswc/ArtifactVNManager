using System;
using System.Threading;

namespace ArtifactVNManager.ViewModels;

/// <summary>
/// Marks the current async flow as already holding an image download lane. Inner downloads (gallery
/// images, portraits) then run inside that lane instead of taking another slot, so the configured
/// limit counts games rather than individual files.
/// </summary>
internal static class ImageDownloadScope
{
    private static readonly AsyncLocal<int> Depth = new();

    internal static bool IsAdmitted => Depth.Value > 0;

    internal static IDisposable Enter()
    {
        Depth.Value++;
        return new Exit();
    }

    private sealed class Exit : IDisposable
    {
        public void Dispose() => Depth.Value--;
    }
}
