using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class AddGameMetadataView : UserControl
{
    public AddGameMetadataView() => InitializeComponent();

    internal AddGameWindow? Owner { get; set; }

    private void ChangeSearchTitle(object? sender, TextChangedEventArgs e) => Owner?.ChangeSearchTitle(sender, e);
    private void SearchOnEnter(object? sender, KeyEventArgs e) => Owner?.SearchOnEnter(sender, e);
    private void ChangeSearchSource(object? sender, SelectionChangedEventArgs e) => Owner?.ChangeSearchSource(sender, e);
    private void Search(object? sender, RoutedEventArgs e) => Owner?.Search(sender, e);
    private void SelectResult(object? sender, SelectionChangedEventArgs e) => Owner?.SelectResult(sender, e);

    // 勾选后立刻翻译当前显示的简介，而不是等下一次选择。
    private void TranslateToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (TranslateDescriptionSwitch.IsChecked == true)
            Owner?.RetranslateDescription();
    }
}
