using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class AddGamePathView : UserControl
{
    public AddGamePathView() => InitializeComponent();

    internal AddGameWindow? Owner { get; set; }

    private void Browse(object? sender, RoutedEventArgs e) => Owner?.Browse(sender, e);
    private void BrowseBundle(object? sender, RoutedEventArgs e) => Owner?.BrowseBundle(sender, e);
    private void ChangeLocalMode(object? sender, RoutedEventArgs e)
    {
        if (PathError is { } error)
            error.IsVisible = false;
    }
}
