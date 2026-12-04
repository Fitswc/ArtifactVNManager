using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class AddGameMetadataPreview : UserControl
{
    public AddGameMetadataPreview() => InitializeComponent();

    internal AddGameWindow? Owner { get; set; }

    private void ArrangeDetailHeader(object? sender, SizeChangedEventArgs e)
    {
        bool stack = e.NewSize.Width < 370;
        Grid.SetColumn(Details, stack ? 0 : 1);
        Grid.SetColumnSpan(Details, stack ? 2 : 1);
        Grid.SetRow(Details, stack ? 1 : 0);
        CoverFrame.Margin = stack ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 16, 0);
    }

    private void PreviewCover(object? sender, RoutedEventArgs e) => Owner?.PreviewCover(sender, e);
}
