using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GalManager.Core.Library;
using GalManager.Infrastructure.Data;

namespace GalManager.ViewModels;

public sealed partial class GameDetailsViewModel(
    MainViewModel library,
    GameCard card,
    Func<GameCard, Task> edit,
    Func<GameCard, Task> search) : ViewModelBase
{
    private MarkdownNote? _note;
    private int _refreshRevision;

    public MainViewModel Library => library;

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
    [ObservableProperty] public partial string? NoteMessage { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveNote))]
    public partial bool NoteHasConflict { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditNote), nameof(CanSaveNote))]
    public partial bool NoteReady { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditNote), nameof(CanSaveNote))]
    public partial bool NoteBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedNote), nameof(CanSaveNote))]
    public partial string? NoteText { get; set; }

    public bool HasUnsavedNote => _note is { } original && original.Text != (NoteText ?? "");
    public bool CanEditNote => NoteReady && !NoteBusy;
    public bool CanSaveNote => CanEditNote && HasUnsavedNote && !NoteHasConflict;

    internal async Task RefreshAsync(GameCard current)
    {
        Card = current;
        int revision = ++_refreshRevision;
        if (!NoteReady && !NoteBusy)
            await LoadNoteAsync();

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

    [RelayCommand]
    private async Task LoadNoteAsync()
    {
        if (NoteBusy)
            return;
        NoteBusy = true;
        try
        {
            _note = await library.ReadNoteAsync(Card.Game.Id);
            NoteText = _note.Text;
            NoteReady = true;
            NoteHasConflict = false;
            NoteMessage = null;
        }
        catch (Exception error)
        {
            NoteMessage = error.Message;
        }
        finally
        {
            NoteBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveNoteAsync()
    {
        if (!CanSaveNote || _note is not { } original)
            return;
        NoteBusy = true;
        try
        {
            _note = await library.SaveNoteAsync(Card.Game.Id, original, NoteText ?? "");
            NoteHasConflict = false;
            NoteMessage = "笔记已保存。";
            OnPropertyChanged(nameof(HasUnsavedNote));
        }
        catch (Exception error)
        {
            NoteHasConflict = error is MarkdownNoteChangedException;
            NoteMessage = error.Message;
        }
        finally
        {
            NoteBusy = false;
        }
    }

    [RelayCommand]
    private async Task OpenNoteExternallyAsync()
    {
        try
        {
            await library.OpenNoteAsync(Card.Game.Id);
        }
        catch (Exception error)
        {
            NoteMessage = error.Message;
        }
    }
}
