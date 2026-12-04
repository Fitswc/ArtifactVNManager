using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class GameEditorLocalView : UserControl
{
    public GameEditorLocalView() => InitializeComponent();

    internal GameEditorWindow? Owner { get; set; }

    private void ChooseExecutable(object? sender, RoutedEventArgs e) => Owner?.ChooseExecutable(sender, e);
    private void ChooseBundle(object? sender, RoutedEventArgs e) => Owner?.ChooseBundle(sender, e);
    private void ChooseDirectory(object? sender, RoutedEventArgs e) => Owner?.ChooseDirectory(sender, e);
    private void ChooseWalkthrough(object? sender, RoutedEventArgs e) => Owner?.ChooseWalkthrough(sender, e);
    private void ClearWalkthrough(object? sender, RoutedEventArgs e) => Owner?.ClearWalkthrough(sender, e);
    private void ClearMonitor(object? sender, RoutedEventArgs e) => Owner?.ClearMonitor(sender, e);
}
