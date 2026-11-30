using System;
using Avalonia;
using Avalonia.Controls;

namespace GalManager.Views;

public sealed class MediaFrame : Decorator
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsFinite(availableSize.Width))
            return base.MeasureOverride(availableSize);

        var frameSize = new Size(availableSize.Width, availableSize.Width * 9 / 16);
        Child?.Measure(frameSize);
        return frameSize;
    }
}
