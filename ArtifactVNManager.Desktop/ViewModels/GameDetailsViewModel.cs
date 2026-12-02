using System;
using System.Diagnostics;
using System.Linq;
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

    internal async Task RefreshAsync(GameCard current)
    {
        Card = current;
        int revision = ++_refreshRevision;
        RatingSources = null;
        EstimatedPlaytime = null;
        Characters = [];

        try
        {
            var (description, details) = await library.ReadScrapedDetailsAsync(current.Game.Id);
            if (revision == _refreshRevision)
            {
                Description = ScrapedDetailsText.Format(description, details, forPreview: false);
                RatingSources = ScrapedDetailsText.FormatRatingSources(details);
                EstimatedPlaytime = ScrapedDetailsText.FormatEstimatedPlaytime(details);
                var characters = details?.Characters ?? [];
                _ = library.PrefetchCharacterPortraitsAsync(current.Game.Id, current.Title, characters);
                Characters = [.. characters.Select(character => new CharacterCard(character, library, current.Game.Id))];
            }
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
            library.Notify(error.Message);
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
            library.Notify(error.Message);
        }
    }

    private static string? SourcePage(LibraryGame game)
    {
        if (game.VndbId is { Length: > 1 } vndb && vndb[0] == 'v' && vndb.Skip(1).All(char.IsAsciiDigit))
            return $"https://vndb.org/{vndb}";
        if (game is { ExternalSource: "mixed", ExternalId: { } mixed })
        {
            var link = mixed.Split(':', 2);
            if (link is [var source, { Length: > 0 } id] && id.All(char.IsAsciiDigit))
                return source switch { "bangumi" => $"https://bgm.tv/subject/{id}", "ymgal" => $"https://www.ymgal.games/GA{id}", _ => null };
        }
        if (game.ExternalSource == "bangumi" && game.ExternalId is { Length: > 0 } bangumi && bangumi.All(char.IsAsciiDigit))
            return $"https://bgm.tv/subject/{bangumi}";
        if (game.ExternalSource == YmgalScraper.SourceId && game.ExternalId is { Length: > 0 } ymgal && ymgal.All(char.IsAsciiDigit))
            return $"https://www.ymgal.games/GA{ymgal}";
        return null;
    }
}
