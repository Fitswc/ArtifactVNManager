using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class AddGameOpeningVideoView : UserControl
{
    public AddGameOpeningVideoView() => InitializeComponent();

    internal AddGameWindow? Owner { get; set; }

    private void ResizeOpeningVideoPreview(object? sender, SizeChangedEventArgs e) => Owner?.ResizeOpeningVideoPreview(sender, e);
    private void SelectBatchOpeningGame(object? sender, SelectionChangedEventArgs e) => Owner?.SelectBatchOpeningGame(sender, e);
    private void ChangeOpeningVideoSource(object? sender, SelectionChangedEventArgs e) => Owner?.ChangeOpeningVideoSource(sender, e);
    private void ChangeOpeningVideoQuery(object? sender, TextChangedEventArgs e) => Owner?.ChangeOpeningVideoQuery(sender, e);
    private void SearchOpeningVideoOnEnter(object? sender, KeyEventArgs e) => Owner?.SearchOpeningVideoOnEnter(sender, e);
    private void SubmitOpeningVideoSearch(object? sender, RoutedEventArgs e) => Owner?.SubmitOpeningVideoSearch(sender, e);
    private void ToggleSteamOpeningVideo(object? sender, RoutedEventArgs e) => Owner?.ToggleSteamOpeningVideo(sender, e);
    private void SelectOpeningVideo(object? sender, SelectionChangedEventArgs e) => Owner?.SelectOpeningVideo(sender, e);
    private void ToggleBatchOpeningVideo(object? sender, RoutedEventArgs e) => Owner?.ToggleBatchOpeningVideo(sender, e);
    private void PreviewOpeningVideo(object? sender, RoutedEventArgs e) => Owner?.PreviewOpeningVideo(sender, e);
    private void OpenBilibiliSearch(object? sender, RoutedEventArgs e) => Owner?.OpenBilibiliSearch(sender, e);
}
