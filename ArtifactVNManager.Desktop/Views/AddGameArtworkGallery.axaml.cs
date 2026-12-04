using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class AddGameArtworkGallery : UserControl
{
    public AddGameArtworkGallery() => InitializeComponent();

    internal AddGameWindow? Owner { get; set; }

    private void PreviewGalleryImage(object? sender, RoutedEventArgs e) => Owner?.PreviewGalleryImage(sender, e);
}
