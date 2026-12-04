using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class GameEditorBasicView : UserControl
{
    public GameEditorBasicView() => InitializeComponent();

    internal GameEditorWindow? Owner { get; set; }

    private void FetchScrapedText(object? sender, RoutedEventArgs e) => Owner?.FetchScrapedText(sender, e);
}
