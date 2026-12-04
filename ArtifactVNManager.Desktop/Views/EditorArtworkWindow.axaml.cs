using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class EditorArtworkWindow : Window
{
    private MainViewModel? _library;
    private readonly ArtworkPreviewSession? _previews;
    private Func<byte[], CancellationToken, Task<string>>? _stage;
    private CancellationTokenSource? _operation;
    private readonly bool _includePortraits;
    private readonly Dictionary<EditorArtworkCandidate, string> _staged = [];

    public bool AllowsMultiple { get; }

    public EditorArtworkWindow() => InitializeComponent();

    internal EditorArtworkWindow(MainViewModel library, string title, string? preferredSource,
        IEnumerable<IMetadataScraper> sources, ScraperGameIds ids, ArtworkPreviewSession previews,
        Func<byte[], CancellationToken, Task<string>> stage,
        bool includePortraits, bool allowsMultiple) : this()
    {
        _library = library;
        _previews = previews;
        Images.SetValue(RemoteArtworkThumbnail.PreviewCacheProperty, previews.Bitmaps);
        _stage = stage;
        _includePortraits = includePortraits;
        AllowsMultiple = allowsMultiple;
        if (allowsMultiple)
            Images.SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        SelectAllBox.IsVisible = allowsMultiple;
        UpdateSelectAll();
        Title = title;
        var options = sources.Select(source => new ArtworkSource(source, source switch
        {
            VndbScraper => ids.VndbId,
            YmgalScraper => ids.YmgalId,
            BangumiScraper => ids.BangumiId,
            _ => null
        })).Where(option => option.Id is not null).ToArray();
        Sources.ItemsSource = options;
        Sources.SelectedItem = options.FirstOrDefault(option => option.Scraper.Id == preferredSource) ?? options.FirstOrDefault();
        Status.Text = options.Length == 0 ? "没有可用于获取图片的已关联刮削源。仍可从本地选择。" : "";
    }

    private void ChangeSource(object? sender, SelectionChangedEventArgs e)
    {
        Images.ItemsSource = null;
        UpdateSelectAll();
        Status.Text = Sources.SelectedItem is null ? "没有可用于获取图片的已关联刮削源。仍可从本地选择。" : "";
    }

    private async void Fetch(object? sender, RoutedEventArgs e) => await LoadMediaAsync();

    private Task LoadMediaAsync() => Sources.SelectedItem is ArtworkSource { Id: { } id, Scraper: var source }
        ? RunAsync(async request =>
        {
            Images.ItemsSource = null;
            UpdateSelectAll();
            Status.Text = $"正在获取 {source.Name} 图片…";
            IReadOnlyList<EditorArtworkCandidate> images;
            if (source is VndbScraper vndb)
            {
                var gallery = await vndb.GetSafeGalleryAsync(id, request.Token);
                int screenshot = 0;
                images = gallery.Images.Select(artwork => CreateCandidate(source, artwork.Thumbnail,
                    artwork.Original ?? artwork.Thumbnail, artwork.IsCover ? "封面" : $"游戏截图 {++screenshot}")).ToArray();
            }
            else
                images = await ReadCoverAndPortraitsAsync(source, id, request);

            request.Token.ThrowIfCancellationRequested();
            Images.ItemsSource = images;
            UpdateSelectAll();
            Status.Text = images.Count == 0 ? "该档案没有可用图片。" : $"可选图片 {images.Count} 张";
        }) : Task.CompletedTask;

    private async Task<IReadOnlyList<EditorArtworkCandidate>> ReadCoverAndPortraitsAsync(IMetadataScraper source, string id,
        CancellationTokenSource request)
    {
        if (source is BangumiScraper)
            return BangumiScraper.CoverAddress(id) is { } cover ? [CreateCandidate(source, cover, cover, "封面")] : [];

        var game = new ScrapedGame(source.Id, id, "");
        var details = await _library!.ReadScraperDetailsAsync(new ScraperSearchRow(source, game), request, showActivity: false);
        var images = new List<EditorArtworkCandidate>();
        if (_includePortraits && details.Details?.Characters is { } characters)
            foreach (var character in characters)
                if (character.Image is { } portrait)
                    images.Add(CreateCandidate(source, portrait, portrait, character.Name));
        if ((details.CoverOriginal ?? details.CoverThumbnail) is { } address)
            images.Add(CreateCandidate(source, details.CoverThumbnail ?? address, address, "封面"));
        return images;
    }

    private EditorArtworkCandidate CreateCandidate(IMetadataScraper source, Uri thumbnail, Uri original, string label) =>
        new(label, source, original, _previews!.GetLoader(_library!, source, thumbnail));

    private async void PickLocal(object? sender, RoutedEventArgs e) => await RunAsync(async request =>
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择图片",
            AllowMultiple = AllowsMultiple,
            FileTypeFilter = [FilePickerFileTypes.ImageAll]
        });
        if (files.Count == 0)
            return;

        var paths = new List<string>(files.Count);
        foreach (var file in files)
        {
            string path = file.TryGetLocalPath() ?? throw new ArgumentException("请选择本地文件。");
            using var image = await Task.Run(() => LocalArtwork.Decode(path, 180), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (image is null)
                throw new InvalidDataException($"无法读取图片：{Path.GetFileName(path)}。");
            paths.Add(path);
        }
        Close(paths.ToArray());
    });

    private async void UseSelection(object? sender, RoutedEventArgs e)
    {
        var selected = Images.Items.OfType<EditorArtworkCandidate>()
            .Where(image => Images.SelectedItems?.Contains(image) == true).ToArray();
        if (selected.Length == 0 || _stage is null)
            return;

        await RunAsync(async request =>
        {
            var paths = new List<string>(selected.Length);
            foreach (var image in selected)
            {
                Status.Text = $"正在导入 {paths.Count + 1}/{selected.Length} · {image.Label}";
                if (!_staged.TryGetValue(image, out string? path))
                {
                    var bytes = await Task.Run(() => _library!.DownloadScraperImageAsync(image.Source, image.Original,
                        original: true, request, showActivity: false), request.Token);
                    using var preview = await ScraperCover.DecodeAsync(bytes, 180, request.Token);
                    path = await _stage(bytes, request.Token);
                    _staged.Add(image, path);
                }
                paths.Add(path);
            }
            request.Token.ThrowIfCancellationRequested();
            Close(paths.ToArray());
        });
    }

    private void ChangeSelection(object? sender, SelectionChangedEventArgs e) => UpdateSelectAll();

    private void ToggleAll(object? sender, RoutedEventArgs e)
    {
        if (Images.SelectedItems?.Count == Images.Items.Count)
            Images.UnselectAll();
        else
            Images.SelectAll();
        UpdateSelectAll();
    }

    private void UpdateSelectAll()
    {
        int total = Images.Items.Count;
        int selected = Images.SelectedItems?.Count ?? 0;
        bool allSelected = total > 0 && selected == total;
        SelectAllBox.IsEnabled = _operation is null && total > 0;
        SelectAllBox.IsChecked = selected == 0 ? false : allSelected ? true : null;
        SelectAllBox.Content = allSelected ? $"取消全选（{selected}/{total}）" : $"全选（{selected}/{total}）";
    }

    private async Task RunAsync(Func<CancellationTokenSource, Task> action)
    {
        if (_operation is not null || _library is null)
            return;

        using var request = new CancellationTokenSource();
        _operation = request;
        SourceActions.IsEnabled = Images.IsEnabled = LocalButton.IsEnabled = ApplyAction.IsEnabled = false;
        UpdateSelectAll();
        try
        {
            await action(request);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                Status.Text = error.Message;
        }
        finally
        {
            _operation = null;
            SourceActions.IsEnabled = Images.IsEnabled = LocalButton.IsEnabled = ApplyAction.IsEnabled = true;
            UpdateSelectAll();
        }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _operation?.Cancel();
        base.OnClosed(e);
    }

    private sealed record ArtworkSource(IMetadataScraper Scraper, string? Id)
    {
        public override string ToString() => Scraper.Name;
    }
}

public sealed record EditorArtworkCandidate(
    string Label,
    IMetadataScraper Source,
    Uri Original,
    Func<int, CancellationTokenSource, Task<Bitmap?>> Preview);
