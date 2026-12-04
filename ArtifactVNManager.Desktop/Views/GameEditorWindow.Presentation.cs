using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class GameEditorWindow
{
    private readonly ObservableCollection<EditorImage> _images = [];
    private readonly CancellationTokenSource _imageLifetime = new();
    private MainViewModel? _editorLibrary;
    private string? _preferredScraper;
    private GamePresentation _storedPresentation = new();
    private GamePresentation _initialPresentation = new();
    private Task _imageLoad = Task.CompletedTask;
    private DirectoryInfo? _imageDownloads;

    private void InitializePresentation(MainViewModel library, GameCard card, GamePresentation stored,
        GamePresentation initial, string[] coverUrls)
    {
        _editorLibrary = library;
        _preferredScraper = card.Game.ExternalSource ?? (card.Game.VndbId is null ? null : "vndb");
        _storedPresentation = stored;
        _initialPresentation = initial;
        BasicPage.DescriptionText.Text = initial.Description;
        BasicPage.HomeDetailsText.Text = initial.HomeDetails;
        MediaPage.BackdropPath.Text = initial.BackdropPath;
        MediaPage.OpeningVideoPath.Text = initial.OpeningVideoPath;
        MediaPage.ImageQuery.Text = card.Title;
        MediaPage.ImageChoices.ItemsSource = _images;
        foreach (var character in initial.Characters ?? [])
            CharactersPage.Characters.Add(new EditorCharacter(character));
        CharactersPage.CharacterList.SelectedIndex = CharactersPage.Characters.Count == 0 ? -1 : 0;

        Opened += (_, _) => _imageLoad = LoadImagesAsync(async () =>
        {
            var (sources, warning) = await library.ReadScraperSourcesAsync();
            _imageLifetime.Token.ThrowIfCancellationRequested();
            var options = sources.Select(source => new EditorSource(source)).ToArray();
            MediaPage.ImageSource.ItemsSource = options;
            var savedSource = sources.FirstOrDefault(source => source.Id == card.Game.ExternalSource)
                ?? sources.FirstOrDefault(source => source.Id == "vndb" && card.Game.VndbId is not null);
            MediaPage.ImageSource.SelectedItem = options.FirstOrDefault(option => option.Source == savedSource)
                ?? options.FirstOrDefault();

            AddImage(card.CoverPath, "当前封面");
            AddImage(card.HeroPath, "当前主页横幅");
            AddImage(initial.BackdropPath, "当前详情页背景");

            bool loadedSourceCover = false;
            if (savedSource is not null)
            {
                foreach (string url in coverUrls.Distinct())
                    if (Uri.TryCreate(url, UriKind.Absolute, out var address))
                        loadedSourceCover |= await DownloadImageAsync(savedSource, address, $"{savedSource.Name} · 封面") is not null;
            }

            foreach (var character in CharactersPage.Characters.ToArray())
            {
                if (character.Source.Image is not { } address)
                    continue;
                var scraper = address.IdnHost is "cdn.ymgal.games" or "store.ymgal.games"
                    ? sources.FirstOrDefault(source => source.Id == YmgalScraper.SourceId)
                    : savedSource ?? sources.FirstOrDefault(source => source.Id == "vndb");
                if (scraper is not null)
                    character.SourcePreviewPath = await DownloadImageAsync(scraper, address, $"{scraper.Name} · {character.Name}头像");
            }

            if (card.Game.VndbId is { } id)
            {
                var gallery = await library.ReadVndbArtworkAsync(card.Game.Id, id, card.Title).WaitAsync(_imageLifetime.Token);
                foreach (string image in gallery.Images)
                    AddImage(image, "VNDB · 游戏图片");
            }

            if (!loadedSourceCover && MediaPage.ImageSource.SelectedItem is EditorSource selected)
                await SearchSourceAsync(selected.Source, card.Title);

            if (warning is not null)
                MediaPage.ImageStatus.Text = warning;
        });
    }

    internal async void SearchImages(object? sender, RoutedEventArgs e)
    {
        if (!_imageLoad.IsCompleted || MediaPage.ImageSource.SelectedItem is not EditorSource source
            || string.IsNullOrWhiteSpace(MediaPage.ImageQuery.Text))
            return;

        _imageLoad = LoadImagesAsync(() => SearchSourceAsync(source.Source, MediaPage.ImageQuery.Text.Trim()));
        await _imageLoad;
    }

    private async Task SearchSourceAsync(IMetadataScraper scraper, string query)
    {
        var found = await _editorLibrary!.SearchMetadataAsync(scraper, query, _imageLifetime, showActivity: false);
        foreach (var game in found.Games.Take(8))
        {
            if ((game.CoverOriginal ?? game.CoverThumbnail) is { } address)
                await DownloadImageAsync(scraper, address, $"{scraper.Name} · {game.Title}");
        }
    }

    private async Task LoadImagesAsync(Func<Task> load)
    {
        MediaPage.ImageStatus.Text = "正在加载图片…";
        try
        {
            await load();
            if (MediaPage.ImageStatus.Text == "正在加载图片…")
                MediaPage.ImageStatus.Text = _images.Count == 0 ? "暂无候选图片，可换来源搜索或从本地选择。" : $"可选图片 {_images.Count} 张";
        }
        catch (OperationCanceledException) when (_imageLifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            MediaPage.ImageStatus.Text = $"部分图片加载失败。{error.Message}";
        }
    }

    private async Task<string?> DownloadImageAsync(IMetadataScraper scraper, Uri address, string label)
    {
        try
        {
            var bytes = await _editorLibrary!.DownloadScraperImageAsync(scraper, address, original: true,
                _imageLifetime, showActivity: false);
            using var preview = await ScraperCover.DecodeAsync(bytes, 160, _imageLifetime.Token);
            _imageDownloads ??= Directory.CreateTempSubdirectory("GalManager-Editor-");
            string path = Path.Combine(_imageDownloads.FullName, $"{Guid.NewGuid():N}.img");
            await File.WriteAllBytesAsync(path, bytes, _imageLifetime.Token);
            AddImage(path, label);
            return path;
        }
        catch (Exception error) when (!_imageLifetime.IsCancellationRequested &&
                                      error is HttpRequestException or IOException or ArgumentException
                                          or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            MediaPage.ImageStatus.Text = $"无法加载部分图片，可继续选择已加载的图片。{error.Message}";
            return null;
        }
    }

    private void AddImage(string? path, string label)
    {
        if (path is not null && !_images.Any(image => image.Path == path))
            _images.Add(new EditorImage(path, label));
    }

    internal void UseImage(object? sender, RoutedEventArgs e)
    {
        if (MediaPage.ImageChoices.SelectedItem is not EditorImage image)
            return;
        switch (MediaPage.ImageTarget.SelectedIndex)
        {
            case 0: MediaPage.CoverPath.Text = image.Path; break;
            case 1: MediaPage.BannerPath.Text = image.Path; break;
            case 2: MediaPage.BackdropPath.Text = image.Path; break;
            case 3 when CharactersPage.CharacterList.SelectedItem is EditorCharacter character:
                character.ImagePath = image.Path;
                break;
            case 3: MediaPage.ImageStatus.Text = "请先选择要更换头像的角色。"; break;
        }
    }

    internal async void ChooseBackdrop(object? sender, RoutedEventArgs e) =>
        await ChooseImageAsync(MediaPage.BackdropPath, "选择详情页背景");

    internal async void ChooseOpeningVideo(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        FilePickerFileType video = new("片头视频") { Patterns = ["*.mp4", "*.webm", "*.ts"] };
        if (await StorageProvider.PickLocalFileAsync("选择片头视频", [video]) is { } path)
            MediaPage.OpeningVideoPath.Text = path;
    });

    internal async void ChooseCharacterImage(object? sender, RoutedEventArgs e)
    {
        if (CharactersPage.CharacterList.SelectedItem is EditorCharacter character)
            await PickAsync(async () =>
            {
                if (await StorageProvider.PickLocalFileAsync("选择角色头像", [FilePickerFileTypes.ImageAll]) is { } path)
                    character.ImagePath = await ValidateLocalImageAsync(path);
            });
    }

    private GamePresentation ReadPresentation()
    {
        var characters = CharactersPage.Characters.Select(character => character.Read()).ToArray();
        return new GamePresentation(
            BasicPage.DescriptionText.Text == _initialPresentation.Description ? _storedPresentation.Description : BasicPage.DescriptionText.Text ?? "",
            BasicPage.HomeDetailsText.Text == _initialPresentation.HomeDetails ? _storedPresentation.HomeDetails : BasicPage.HomeDetailsText.Text ?? "",
            MediaPage.BackdropPath.Text == _initialPresentation.BackdropPath ? _storedPresentation.BackdropPath : MediaPage.BackdropPath.Text,
            MediaPage.OpeningVideoPath.Text == _initialPresentation.OpeningVideoPath ? _storedPresentation.OpeningVideoPath : MediaPage.OpeningVideoPath.Text,
            characters.SequenceEqual(_initialPresentation.Characters ?? []) ? _storedPresentation.Characters : characters);
    }

    protected override async void OnClosed(EventArgs e)
    {
        _imageLifetime.Cancel();
        base.OnClosed(e);
        await _imageLoad;
        _imageLifetime.Dispose();
        try
        {
            _imageDownloads?.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"无法清理编辑器图片预览：{error.Message}");
        }
    }

    private sealed record EditorSource(IMetadataScraper Source)
    {
        public override string ToString() => Source.Name;
    }
}

public sealed record EditorImage(string Path, string Label);

public sealed partial class EditorCharacter : ObservableObject
{
    internal GameCharacter Source { get; }

    internal EditorCharacter(GameCharacter source)
    {
        Source = source;
        Name = source.Name;
        VoiceActor = source.VoiceActor;
        ImagePath = source.LocalImagePath;
    }

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string? VoiceActor { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewPath))]
    public partial string? ImagePath { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewPath))]
    public partial string? SourcePreviewPath { get; set; }

    public string? PreviewPath => string.IsNullOrWhiteSpace(ImagePath) ? SourcePreviewPath : ImagePath;

    internal GameCharacter Read()
    {
        if (string.IsNullOrWhiteSpace(Name))
            throw new ArgumentException("请输入角色名。");
        return Source with { Name = Name.Trim(), VoiceActor = VoiceActor?.Trim(), LocalImagePath = ImagePath };
    }
}
