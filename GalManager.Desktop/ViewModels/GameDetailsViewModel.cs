using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GalManager.Core.Library;

namespace GalManager.ViewModels;

public sealed partial class GameDetailsViewModel(
    MainViewModel library,
    GameCard card,
    Func<GameCard, Task> edit,
    Func<GameCard, Task> search) : ViewModelBase
{
    private int _refreshRevision;

    public MainViewModel Library => library;
    public string BackLabel => Library.IsHome ? "返回主页" : "返回游戏库";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle), nameof(AlternateTitle), nameof(HasAlternateTitle), nameof(HasSourcePage), nameof(TitleToggleLabel))]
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

    [ObservableProperty] public partial string? Description { get; private set; }
    [ObservableProperty] public partial string? ActionMessage { get; private set; }
    internal async Task RefreshAsync(GameCard current)
    {
        Card = current;
        int revision = ++_refreshRevision;

        try
        {
            string? description = await library.ReadDescriptionAsync(current.Game.Id);
            if (revision == _refreshRevision)
                Description = string.IsNullOrWhiteSpace(description) ? "暂无简介" : description;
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
        if (game.ExternalSource == "bangumi" && game.ExternalId is { Length: > 0 } bangumi && bangumi.All(char.IsAsciiDigit))
            return $"https://bgm.tv/subject/{bangumi}";
        return null;
    }
}
