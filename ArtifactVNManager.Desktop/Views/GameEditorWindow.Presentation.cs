using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private readonly CancellationTokenSource _imageLifetime = new();
    private MainViewModel? _editorLibrary;
    private LibraryGame? _editedGame;
    private string? _preferredScraper;
    private GamePresentation _storedPresentation = new();
    private GamePresentation _initialPresentation = new();
    private Task _imageLoad = Task.CompletedTask;
    private Task _sourceLoad = Task.CompletedTask;
    private IReadOnlyList<IMetadataScraper> _mediaSources = [];
    private Task _characterLoad = Task.CompletedTask;
    private DirectoryInfo? _imageDownloads;

    private void InitializePresentation(MainViewModel library, GameCard card, GamePresentation stored,
        GamePresentation initial)
    {
        _editorLibrary = library;
        _editedGame = card.Game;
        _preferredScraper = card.Game.ExternalSource ?? (card.Game.VndbId is null ? null : "vndb");
        _storedPresentation = stored;
        _initialPresentation = initial;
        BasicPage.DescriptionText.Text = initial.Description;
        InitializeBackdropFiles(initial);
        MediaPage.ShowOpeningVideo(initial.OpeningVideoPath, canClear: stored.OpeningVideoPath is not null);
        foreach (var character in initial.Characters ?? [])
        {
            var entry = new EditorCharacter(character);
            LoadCachedCharacterPreview(library, card.Game.Id, entry);
            CharactersPage.Characters.Add(entry);
        }
        CharactersPage.CharacterList.SelectedIndex = CharactersPage.Characters.Count == 0 ? -1 : 0;

        Opened += (_, _) =>
        {
            _sourceLoad = LoadEditorSourcesAsync(library, card);
            _imageLoad = LoadLocalMediaAsync(library, card);
        };
    }

    private async Task LoadEditorSourcesAsync(MainViewModel library, GameCard card)
    {
        try
        {
            var (sources, _) = await library.ReadScraperSourcesAsync();
            if (_imageLifetime.IsCancellationRequested)
                return;

            _mediaSources = sources;
            var roleSources = sources.OfType<IMetadataScraperWithDetails>().Select(source => new EditorSource(source)).ToArray();
            CharactersPage.CharacterSource.ItemsSource = roleSources;
            CharactersPage.CharacterSource.SelectedItem = roleSources.FirstOrDefault(option => option.Source.Id == card.Game.ExternalSource)
                ?? roleSources.FirstOrDefault(option => option.Source.Id == YmgalScraper.SourceId)
                ?? roleSources.FirstOrDefault();
            if (roleSources.Length == 0)
                SetCharacterFetchStatus("没有启用支持角色信息的刮削器。");
        }
        catch (Exception error)
        {
            if (!_imageLifetime.IsCancellationRequested)
                ReportError(error.Message);
        }
    }

    internal void FetchCharacters()
    {
        if (_saving || !_characterLoad.IsCompleted || _editorLibrary is not { } library || _editedGame is not { } game
            || CharactersPage.CharacterSource.SelectedItem is not EditorSource { Source: IMetadataScraperWithDetails source })
            return;

        bool needsYmgalId = source is YmgalScraper or MixedScraper;
        string? sourceGameId = needsYmgalId ? _scraperIds.YmgalId : game.ExternalSource == source.Id ? game.ExternalId : null;
        if (string.IsNullOrWhiteSpace(sourceGameId))
        {
            string sourceName = needsYmgalId ? "月幕Gal" : source.Name;
            SetCharacterFetchStatus($"缺少 {sourceName} 游戏 ID。请先在「信息」页从刮削源导入这款游戏的资料。");
            return;
        }

        var metadata = source is MixedScraper
            ? new ScrapedGame(source.Id, $"{YmgalScraper.SourceId}:{sourceGameId}", game.Title,
                Details: new ScrapedGameDetails(YmgalId: sourceGameId))
            : new ScrapedGame(source.Id, sourceGameId, game.Title);
        _characterLoad = FetchCharactersAsync(library, game.Id, new ScraperSearchRow(source, metadata));
    }

    private async Task FetchCharactersAsync(MainViewModel library, string gameId, ScraperSearchRow row)
    {
        CharactersPage.CharacterFetchPanel.IsEnabled = SaveButton.IsEnabled = false;
        SetCharacterFetchStatus($"正在从 {row.Scraper.Name} 获取角色信息…");
        try
        {
            var details = await library.ReadScraperDetailsAsync(row, _imageLifetime, showActivity: false);
            _imageLifetime.Token.ThrowIfCancellationRequested();
            if (details.Details?.Characters is not { Length: > 0 } characters)
            {
                SetCharacterFetchStatus($"{row.Scraper.Name} 的这条游戏档案没有角色信息。");
                return;
            }

            var imported = characters.Select(MergeCharacter).Distinct().ToArray();
            AddScraperIds(ScraperGameIds.From(details));
            if (CharactersPage.CharacterList.SelectedItem is null)
                CharactersPage.CharacterList.SelectedIndex = 0;

            foreach (var character in imported)
                LoadCachedCharacterPreview(library, gameId, character);

            bool missingImage = imported.Any(character => character.Source.Image is not null && character.PreviewPath is null);
            SetCharacterFetchStatus(missingImage
                ? $"已获取 {imported.Length} 名角色，部分头像尚无本地文件。点击保存写入游戏库。"
                : $"已获取 {imported.Length} 名角色。点击保存写入游戏库。");
        }
        catch (OperationCanceledException) when (_imageLifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_imageLifetime.IsCancellationRequested)
                SetCharacterFetchStatus($"无法获取角色信息。{error.Message}");
        }
        finally
        {
            if (!_imageLifetime.IsCancellationRequested)
                CharactersPage.CharacterFetchPanel.IsEnabled = SaveButton.IsEnabled = true;
        }
    }

    private EditorCharacter MergeCharacter(GameCharacter incoming)
    {
        var names = GameNames.Keys(incoming.Name);
        var existing = CharactersPage.Characters.FirstOrDefault(character => incoming.Id is { } id && character.Source.Id == id)
            ?? CharactersPage.Characters.FirstOrDefault(character => (incoming.Id is null || character.Source.Id is null)
                && GameNames.Keys(character.Name, character.Source.Name).Overlaps(names));
        if (existing is not null)
        {
            existing.ApplyScrapedDetails(incoming);
            return existing;
        }

        var character = new EditorCharacter(incoming);
        CharactersPage.Characters.Add(character);
        return character;
    }

    private static void LoadCachedCharacterPreview(MainViewModel library, string gameId, EditorCharacter character) =>
        character.CachedPortraitPath = library.FindCachedCharacterPortraitPath(gameId, character.Source.Image);

    private void SetCharacterFetchStatus(string message)
    {
        CharactersPage.CharacterFetchStatus.Text = message;
        CharactersPage.CharacterFetchStatus.IsVisible = true;
    }

    internal Task ChooseOpeningVideoAsync() => PickAsync(async () =>
    {
        FilePickerFileType video = new("片头视频") { Patterns = ["*.mp4", "*.webm", "*.ts"] };
        if (await StorageProvider.PickLocalFileAsync("选择片头视频", [video]) is { } path)
            MediaPage.ShowOpeningVideo(path, canClear: true);
    });

    internal Task ChooseCharacterImageAsync(EditorCharacter character) => PickAsync(async () =>
    {
        if (await StorageProvider.PickLocalFileAsync("选择角色头像", [FilePickerFileTypes.ImageAll]) is { } path)
            character.ImagePath = await ValidateLocalImageAsync(path);
    });

    private GamePresentation ReadPresentation()
    {
        var characters = CharactersPage.Characters.Select(character => character.Read()).ToArray();
        return new GamePresentation(
            BasicPage.DescriptionText.Text == _initialPresentation.Description ? _storedPresentation.Description : BasicPage.DescriptionText.Text ?? "",
            _storedPresentation.HomeDetails,
            _legacyBackdrop == _initialPresentation.BackdropPath ? _storedPresentation.BackdropPath : _legacyBackdrop,
            MediaPage.OpeningVideoPath == _initialPresentation.OpeningVideoPath ? _storedPresentation.OpeningVideoPath : MediaPage.OpeningVideoPath,
            characters.SequenceEqual(_initialPresentation.Characters ?? []) ? _storedPresentation.Characters : characters,
            _addedBackdrops.SequenceEqual(_initialPresentation.AdditionalBackdropPaths ?? [])
                ? _storedPresentation.AdditionalBackdropPaths
                : _addedBackdrops.Count == 0 ? null : _addedBackdrops.ToArray(),
            _hideBannerBackdrop);
    }

    /// <summary>被移除的 VNDB 背景只删缓存文件，不写进展示配置，下次下载会重新补回图库。</summary>
    private string[] ReadRemovedVndbBackdrops() => [.. _removedVndbBackdrops];

    protected override async void OnClosed(EventArgs e)
    {
        _imageLifetime.Cancel();
        _artworkPreviews?.Clear();
        _artworkPreviews = null;
        MediaPage.ClearPreviews();
        base.OnClosed(e);
        await Task.WhenAll(_imageLoad, _sourceLoad, _characterLoad);
        _imageLifetime.Dispose();
        try
        {
            await _stagedImage;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // The image picker reports write failures before the editor closes.
        }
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

public sealed partial class EditorCharacter : ObservableObject
{
    internal GameCharacter Source { get; private set; }

    internal EditorCharacter(GameCharacter source)
    {
        Source = source;
        Name = source.Name;
        VoiceActor = source.VoiceActor;
        ImagePath = File.Exists(source.LocalImagePath) ? source.LocalImagePath : null;
    }

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string? VoiceActor { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewPath))]
    public partial string? ImagePath { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewPath))]
    public partial string? CachedPortraitPath { get; set; }

    public string? PreviewPath
    {
        get => string.IsNullOrWhiteSpace(ImagePath) ? CachedPortraitPath : ImagePath;
        set
        {
            // 自动显示缓存图时保留原头像设置，只有手动改动才记录覆盖。
            if (value != PreviewPath)
                ImagePath = value ?? "";
        }
    }

    internal void ApplyScrapedDetails(GameCharacter character)
    {
        if (string.IsNullOrWhiteSpace(VoiceActor))
            VoiceActor = character.VoiceActor;

        Source = Source with
        {
            Id = character.Id ?? Source.Id,
            VoiceActorId = character.VoiceActorId ?? Source.VoiceActorId,
            Position = character.Position ?? Source.Position,
            Image = character.Image ?? Source.Image
        };
    }

    internal GameCharacter Read()
    {
        if (string.IsNullOrWhiteSpace(Name))
            throw new ArgumentException("请输入角色名。");
        string? path = ImagePath is null ? Source.LocalImagePath : string.IsNullOrWhiteSpace(ImagePath) ? null : ImagePath;
        return Source with { Name = Name.Trim(), VoiceActor = VoiceActor?.Trim(), LocalImagePath = path };
    }
}
