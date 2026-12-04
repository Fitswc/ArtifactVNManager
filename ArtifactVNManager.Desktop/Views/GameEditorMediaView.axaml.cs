using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class GameEditorMediaView : UserControl
{
    private readonly ArtworkCache _videoPreviews = new(capacity: 4, maxCachedPixels: 256_000);

    public GameEditorMediaView()
    {
        InitializeComponent();
        OpeningVideoThumbnail.SetValue(RemoteArtworkThumbnail.PreviewCacheProperty, _videoPreviews);
    }

    internal GameEditorWindow? Owner { get; set; }

    internal string? CoverPath
    {
        get => CoverArtwork.FilePath;
        set
        {
            CoverArtwork.FilePath = value;
            CoverTile.IsVisible = ReplaceCoverButton.IsVisible = !string.IsNullOrWhiteSpace(value);
        }
    }

    internal string? OpeningVideoPath { get; private set; }

    internal void ShowOpeningVideo(string? path, bool canClear)
    {
        bool changed = OpeningVideoPath != path;
        OpeningVideoPath = path;
        OpeningVideoTile.IsVisible = ReplaceOpeningVideoButton.IsVisible = !string.IsNullOrWhiteSpace(path);
        OpeningVideoTile.ContextMenu = canClear ? OpeningVideoMenu : null;
        ToolTip.SetTip(OpeningVideoTile, Path.GetFileName(path));
        if (changed)
            OpeningVideoThumbnail.Loader = string.IsNullOrWhiteSpace(path) ? null : (width, request) => HomeVideoPlayback.ReadThumbnailAsync(path, width, request.Token);
    }

    internal void ClearPreviews() => _videoPreviews.Clear();

    internal void ShowBackdrops(IEnumerable<EditorBackdrop> backdrops) => BackdropTiles.ItemsSource = backdrops;

    internal void ShowBanner(string? custom, string? automatic)
    {
        BannerArtwork.FilePath = custom ?? automatic;
        BannerTile.IsVisible = ReplaceBannerButton.IsVisible = BannerArtwork.FilePath is not null;
        BannerTile.ContextMenu = custom is null ? null : BannerMenu;
        ToolTip.SetTip(BannerTile, custom is null ? "VNDB 默认横幅" : "自定义主页横幅");
    }

    private async void ChooseCover(object? sender, RoutedEventArgs e) => await (Owner?.ReplaceCoverAsync() ?? Task.CompletedTask);
    private async void ChooseBanner(object? sender, RoutedEventArgs e) => await (Owner?.ReplaceBannerAsync() ?? Task.CompletedTask);
    private async void PickCover(object? sender, RoutedEventArgs e) => await (Owner?.PickCoverAsync() ?? Task.CompletedTask);
    private async void PickBanner(object? sender, RoutedEventArgs e) => await (Owner?.PickBannerAsync() ?? Task.CompletedTask);
    private async void PickBackdrop(object? sender, RoutedEventArgs e) => await (Owner?.PickBackdropAsync() ?? Task.CompletedTask);
    private void ClearCover(object? sender, RoutedEventArgs e) => CoverPath = null;
    private void ClearBanner(object? sender, RoutedEventArgs e) => Owner?.SetBanner(null);

    private void RemoveBackdrop(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditorBackdrop backdrop })
            Owner?.RemoveBackdrop(backdrop);
    }

    private async void ChooseOpeningVideo(object? sender, RoutedEventArgs e) =>
        await (Owner?.ChooseOpeningVideoAsync() ?? Task.CompletedTask);

    private void ClearOpeningVideo(object? sender, RoutedEventArgs e) => ShowOpeningVideo(null, canClear: false);
}

public sealed record EditorBackdrop(string Path, string Label, bool IsBannerFallback = false);
