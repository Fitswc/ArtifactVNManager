using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class GameEditorMediaView : UserControl
{
    public GameEditorMediaView() => InitializeComponent();

    internal GameEditorWindow? Owner { get; set; }

    private void ChooseCover(object? sender, RoutedEventArgs e) => Owner?.ChooseCover(sender, e);
    private void ChooseBanner(object? sender, RoutedEventArgs e) => Owner?.ChooseBanner(sender, e);
    private void ChooseBackdrop(object? sender, RoutedEventArgs e) => Owner?.ChooseBackdrop(sender, e);
    private void ChooseOpeningVideo(object? sender, RoutedEventArgs e) => Owner?.ChooseOpeningVideo(sender, e);
    private void SearchImages(object? sender, RoutedEventArgs e) => Owner?.SearchImages(sender, e);
    private void UseImage(object? sender, RoutedEventArgs e) => Owner?.UseImage(sender, e);
}
