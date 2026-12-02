using System;
using Avalonia;
using Avalonia.Controls;

namespace ArtifactVNManager.Views;

public sealed class MediaFrame : Decorator
{
    private const double AspectRatio = 16d / 9d;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = Math.Min(availableSize.Width, availableSize.Height * AspectRatio);
        if (!double.IsFinite(width))
            return base.MeasureOverride(availableSize);

        var frameSize = new Size(width, width / AspectRatio);
        Child?.Measure(frameSize);
        return frameSize;
    }
}
