using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GalManager.Infrastructure.Data;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class MarkdownNoteWindow : Window
{
    private readonly MainViewModel? _library;
    private readonly string _gameId = "";
    private MarkdownNote _original = new("", false);
    private bool _busy;
    private bool _allowDiscard;
    private bool _conflict;

    public MarkdownNoteWindow() => InitializeComponent();

    internal MarkdownNoteWindow(MainViewModel library, GameCard card, MarkdownNote note) : this()
    {
        _library = library;
        _gameId = card.Game.Id;
        GameTitle.Text = card.Title;
        _original = note;
        Editor.Text = note.Text;
        Opened += (_, _) => Editor.Focus();
        Activated += async (_, _) => await RefreshNoteAsync(discard: false);
    }

    private bool IsChanged => (Editor.Text ?? "") != _original.Text;

    private async Task RefreshNoteAsync(bool discard)
    {
        await RunAsync(async library =>
        {
            var disk = await library.ReadNoteAsync(_gameId);
            if (!discard && disk == _original)
                return;

            if (!discard && IsChanged)
            {
                _conflict = true;
                ShowMessage("外部编辑器已更新笔记，当前草稿已保留。");
                return;
            }

            _original = disk;
            Editor.Text = disk.Text;
            _conflict = false;
            ShowMessage("已载入磁盘上的笔记。");
        });
    }

    private async void Save(object? sender, RoutedEventArgs e)
    {
        if (!IsChanged || _conflict)
            return;

        await RunAsync(async library =>
        {
            try
            {
                _original = await library.SaveNoteAsync(_gameId, _original, Editor.Text ?? "");
                ShowMessage("笔记已保存。");
            }
            catch (MarkdownNoteChangedException)
            {
                _conflict = true;
                throw;
            }
        });
    }

    private async void Reload(object? sender, RoutedEventArgs e) => await RefreshNoteAsync(discard: true);

    private async void OpenExternal(object? sender, RoutedEventArgs e) =>
        await RunAsync(library => library.OpenNoteAsync(_gameId));

    private void OnDraftChanged(object? sender, TextChangedEventArgs e)
    {
        if (IsInitialized)
            UpdateControls();
    }

    private async Task RunAsync(Func<MainViewModel, Task> operation)
    {
        if (_library is null || _busy)
            return;
        _busy = true;
        UpdateControls();
        try
        {
            await operation(_library);
        }
        catch (Exception error)
        {
            ShowMessage(error.Message);
        }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private void UpdateControls()
    {
        Editor.IsReadOnly = _busy;
        ExternalButton.IsEnabled = CloseButton.IsEnabled = DiscardButton.IsEnabled = ReloadButton.IsEnabled = !_busy;
        SaveButton.IsEnabled = !_busy && !_conflict && IsChanged;
        ReloadButton.IsVisible = _conflict;
        if (!IsChanged)
            DiscardButton.IsVisible = false;
    }

    private void ShowMessage(string text)
    {
        Message.Text = text;
        Message.IsVisible = true;
    }

    private void RequestClose(object? sender, RoutedEventArgs e) => Close();

    private void Discard(object? sender, RoutedEventArgs e)
    {
        _allowDiscard = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_busy)
            e.Cancel = true;
        else if (!_allowDiscard && IsChanged)
        {
            e.Cancel = true;
            DiscardButton.IsVisible = true;
            ShowMessage("笔记有未保存的更改。");
        }
        base.OnClosing(e);
    }
}
