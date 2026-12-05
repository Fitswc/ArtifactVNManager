using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.ViewModels;

public sealed partial class GameDetailsViewModel(
    MainViewModel library,
    GameCard card,
    Func<GameCard, Task> edit,
    Func<GameCard, Task> search,
    bool returnToHome) : ViewModelBase
{
    private int _refreshRevision;

    public MainViewModel Library => library;
    internal bool ReturnToHome => returnToHome;
    public string BackLabel => ReturnToHome ? "返回主页" : "返回游戏库";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle), nameof(AlternateTitle), nameof(HasAlternateTitle), nameof(HasSourcePage),
        nameof(TitleToggleLabel), nameof(HasTags))]
    public partial GameCard Card { get; private set; } = card;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle), nameof(AlternateTitle), nameof(HasAlternateTitle), nameof(TitleToggleLabel))]
    public partial bool ShowOriginalTitle { get; private set; }

    public string DisplayTitle => ShowOriginalTitle ? Card.Game.OriginalTitle ?? Card.Title : Card.Game.TranslatedTitle ?? Card.Title;
    public string? AlternateTitle => ShowOriginalTitle ? Card.Game.TranslatedTitle ?? Card.Title : Card.Game.OriginalTitle;
    public bool HasAlternateTitle => !string.IsNullOrWhiteSpace(AlternateTitle) && AlternateTitle != DisplayTitle;
    public string TitleToggleLabel => !ShowOriginalTitle ? "显示原名"
        : Card.Game.TranslatedTitle is null ? "显示库内标题" : "显示译名";
    public bool HasSourcePage => SourcePage(Card.Game) is not null;
    public bool HasTags => Card.Game.Tags.Length > 0;

    [ObservableProperty] public partial string? Description { get; private set; }
    [ObservableProperty] public partial string? RatingSources { get; private set; }
    [ObservableProperty] public partial string? EstimatedPlaytime { get; private set; }
    [ObservableProperty] public partial string? ActionMessage { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCharacters))]
    public partial CharacterCard[] Characters { get; private set; } = [];

    public bool HasCharacters => Characters.Length > 0;

    internal Task RefreshAsync(GameCard current, CancellationToken token)
    {
        Card = current;
        return Task.WhenAll(LoadBackdropAsync(current, token), RefreshTextAsync(current, token));
    }

    internal async Task RefreshTextAsync(GameCard current, CancellationToken token)
    {
        int revision = ++_refreshRevision;
        RatingSources = null;
        EstimatedPlaytime = null;
        Characters = [];

        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var (description, details) = await library.ReadScrapedDetailsAsync(current.Game.Id, request);
            // 编辑或刮削后可能再次刷新。同一详情页只接受最后一次刷新结果。
            if (revision != _refreshRevision)
                return;

            Description = ScrapedDetailsText.Format(description, details, forPreview: false);
            RatingSources = ScrapedDetailsText.FormatRatingSources(details);
            EstimatedPlaytime = ScrapedDetailsText.FormatEstimatedPlaytime(details);
            var characters = details?.Characters ?? [];
            var portraits = await Task.Run(() => characters.Select(character => new CharacterCard(character)).ToArray(),
                request.Token);
            if (!request.IsCancellationRequested && revision == _refreshRevision)
                Characters = portraits;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (revision == _refreshRevision)
                Description = $"无法读取简介。{error.Message}";
        }
    }

    [RelayCommand]
    private void ToggleTitle() => ShowOriginalTitle = !ShowOriginalTitle;

    [RelayCommand]
    private Task LaunchAsync() => library.LaunchLibraryGameAsync(Card);

    [RelayCommand]
    private Task EditAsync() => edit(Card);

    [RelayCommand]
    private Task SearchAsync() => search(Card);

    [RelayCommand]
    private async Task SyncPlayStateAsync()
    {
        ActionMessage = null;
        try
        {
            ActionMessage = await library.SyncVndbPlayStateAsync(Card.Game);
        }
        catch (Exception error)
        {
            library.Notify(error.Message, priority: NotificationPriority.GameDetailsVndbSyncFailed);
        }
    }

    [RelayCommand]
    private void OpenSource()
    {
        if (SourcePage(Card.Game) is not { } address)
            return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            library.Notify(error.Message, priority: NotificationPriority.GameSourcePageOpenFailed);
        }
    }

    private static string? SourcePage(LibraryGame game)
    {
        if (game.VndbId is { Length: > 1 } vndb && vndb[0] == 'v' && vndb.Skip(1).All(char.IsAsciiDigit))
            return $"https://vndb.org/{vndb}";
        string? source = game.ExternalSource;
        string? id = game.ExternalId;
        if (source == "mixed" && id is not null)
        {
            if (id.Split(':', 2) is not [var mixedSource, var mixedId])
                return null;
            source = mixedSource;
            id = mixedId;
        }

        if (source is not ("bangumi" or YmgalScraper.SourceId) || id is not { Length: > 0 } || !id.All(char.IsAsciiDigit))
            return null;

        return source == "bangumi" ? $"https://bgm.tv/subject/{id}" : $"https://www.ymgal.games/GA{id}";
    }
}
