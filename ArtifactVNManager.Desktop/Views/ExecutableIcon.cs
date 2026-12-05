using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ArtifactVNManager.Views;

public sealed class ExecutableIcon : Image
{
    public static readonly StyledProperty<string?> FilePathProperty = AvaloniaProperty.Register<ExecutableIcon, string?>(nameof(FilePath));

    private int _version;
    private static readonly ArtworkCache Icons = new(capacity: 64, maxCachedPixels: 1024);
    private ArtworkCache.Lease? _icon;

    public string? FilePath
    {
        get => GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _version++;
        Replace(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FilePathProperty && this.IsAttachedToVisualTree())
            _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        int version = ++_version;
        Replace(null);
        if (FilePath is not { } path || !Path.IsPathFullyQualified(path)
            || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return;

        var icon = await Icons.GetAsync(path, 32, static (file, _) => PeExecutableIcon.Read(file)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (version == _version)
                Replace(icon);
            else
                icon?.Dispose();
        }, DispatcherPriority.Background);
    }

    private void Replace(ArtworkCache.Lease? icon)
    {
        var previous = _icon;
        _icon = icon;
        Source = icon?.Bitmap;
        previous?.Dispose();
    }
}
