using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ArtifactVNManager.Views;

public partial class AddGameArtworkGallery : UserControl
{
    public AddGameArtworkGallery() => InitializeComponent();

    internal AddGameWindow? Owner { get; set; }

    // 直接改横向偏移：ScrollIntoView 会 raise BringIntoView，冒泡到外层详情滚动条把面板滚到底。
    internal void ResetScroll() =>
        this.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.SetCurrentValue(
            ScrollViewer.OffsetProperty, default);

    private void PreviewGalleryImage(object? sender, RoutedEventArgs e) => Owner?.PreviewGalleryImage(sender, e);
}
