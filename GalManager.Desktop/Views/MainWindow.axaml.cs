using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GalManager.Core.Library;
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class MainWindow : Window
{
    public static TimeSpan LibrarySearchTransitionDuration { get; } = TimeSpan.FromMilliseconds(160);

    private bool _librarySearchOpen;
    private int _librarySearchTransition;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void OpenLibrarySearch(object? sender, RoutedEventArgs e) => await SetLibrarySearchOpenAsync(true);

    private async void CloseLibrarySearch(object? sender, RoutedEventArgs e) => await SetLibrarySearchOpenAsync(false);

    private async void HandleLibrarySearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_librarySearchOpen)
            return;

        e.Handled = true;
        await SetLibrarySearchOpenAsync(false);
    }

    private async Task SetLibrarySearchOpenAsync(bool open)
    {
        if (_librarySearchOpen == open)
            return;

        _librarySearchOpen = open;
        int transition = ++_librarySearchTransition;
        Control incoming = open ? LibrarySearchBox : LibrarySearchButton;
        Control outgoing = open ? LibrarySearchButton : LibrarySearchBox;

        outgoing.IsHitTestVisible = outgoing.IsTabStop = false;
        incoming.IsVisible = incoming.IsHitTestVisible = incoming.IsTabStop = true;
        LibrarySearchCloseButton.IsTabStop = open;
        if (!open)
            LibrarySearchBox.Text = null;

        LibrarySearchSlot.Classes.Set("expanded", open);
        incoming.Opacity = 1;
        outgoing.Opacity = 0;

        Dispatcher.UIThread.Post(() =>
        {
            if (transition == _librarySearchTransition)
                incoming.Focus();
        }, DispatcherPriority.Input);

        await Task.Delay(LibrarySearchTransitionDuration);
        if (transition == _librarySearchTransition)
            outgoing.IsVisible = false;
    }

    private async void AddGame(object? sender, RoutedEventArgs e) => await RunLibraryActionAsync(async viewModel =>
    {
        var dialog = new AddGameWindow(viewModel.SearchVndbAsync, viewModel.AddGameAsync, viewModel.DownloadVndbCoverAsync)
        {
            RequestedThemeVariant = ActualThemeVariant
        };
        if (await dialog.ShowDialog<string?>(this) is { } id)
            await viewModel.RefreshLibraryAsync(id, revealAddedGame: true);
    });

    private void BeginLibraryBatch(object? sender, RoutedEventArgs e)
    {
        if (LibraryBatchActions.IsVisible)
            return;

        LibraryGrid.UnselectAll();
        LibraryGrid.SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        LibraryBatchActions.IsVisible = true;
        LibraryGrid.Focus();
    }

    private void EndLibraryBatch(object? sender, RoutedEventArgs e)
    {
        LibraryGrid.UnselectAll();
        LibraryGrid.SelectionMode = SelectionMode.Single;
        LibraryBatchActions.IsVisible = false;
    }

    private void UpdateLibraryBatchActions(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source != LibraryGrid)
            return;

        int count = LibraryGrid.SelectedItems?.Count ?? 0;
        LibraryBatchCount.Text = $"已选 {count} 项";
        LibraryBatchEdit.IsEnabled = count == 1;
        LibraryBatchRemove.IsEnabled = count > 0;
    }

    private async void EditSelectedGame(object? sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItems is { Count: 1 } games && games[0] is GameCard card)
            await EditGameAsync(card);
    }

    private async void RemoveSelectedGames(object? sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItems is { Count: > 0 } games)
            await RemoveGamesAsync(games.Cast<GameCard>().ToArray());
    }

    private void OpenGameContextMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (!LibraryGrid.IsEnabled || DataContext is not MainViewModel { IsReady: true }
            || e.Source is not Visual source
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: GameCard card } container)
            return;

        var status = GameMenuItem("游玩状态", "FluentIconFlagRegular");
        foreach (var option in PlayState.Options)
        {
            var choice = new MenuItem
            {
                Header = option.Label,
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "GamePlayStatus",
                IsChecked = option.Id == card.Game.Status
            };
            choice.Click += async (_, _) =>
            {
                if (option.Id != card.Game.Status)
                    await ChangePlayStatusAsync(card, option.Id);
            };
            status.Items.Add(choice);
        }

        var edit = GameMenuItem("修改游戏信息", "FluentIconEditRegular");
        edit.Click += async (_, _) => await EditGameAsync(card);

        var download = GameMenuItem("下载游戏信息", "FluentIconArrowDownloadRegular");
        download.IsEnabled = false;

        var open = GameMenuItem("在文件管理器中打开", "FluentIconFolderOpenRegular");
        string? executableDirectory = card.Game.ExecutablePath is { } executable && Path.IsPathFullyQualified(executable)
            ? Path.GetDirectoryName(executable) : null;
        open.IsEnabled = Directory.Exists(executableDirectory);
        open.Click += async (_, _) => await RunLibraryActionAsync(_ =>
        {
            if (executableDirectory is null || !Directory.Exists(executableDirectory))
                throw new DirectoryNotFoundException("启动文件所在目录已不可用。");

            using var process = Process.Start(new ProcessStartInfo(executableDirectory) { UseShellExecute = true });
            return Task.CompletedTask;
        });

        var remove = GameMenuItem("从库中移除游戏", "FluentIconDeleteRegular");
        remove.Click += async (_, _) => await RemoveGamesAsync([card]);

        var menu = new ContextMenu
        {
            Placement = e.TryGetPosition(container, out _) ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft,
            Items = { status, edit, download, open, remove }
        };
        e.Handled = true;
        menu.Open(container);
    }

    private static MenuItem GameMenuItem(string title, string iconResourceKey)
    {
        var item = new MenuItem { Header = title };
        var icon = new PathIcon
        {
            Data = FluentIcons.Resolve(iconResourceKey),
            Width = 17,
            Height = 17
        };
        icon.Bind(PathIcon.ForegroundProperty, new Binding(nameof(MenuItem.Foreground)) { Source = item });
        item.Icon = icon;
        return item;
    }

    private Task EditGameAsync(GameCard card) => RunLibraryActionAsync(async viewModel =>
    {
        string id = card.Game.Id;
        var original = await viewModel.ReadGameForEditAsync(id);
        bool local = !string.IsNullOrWhiteSpace(original.InstallDirectory) || !string.IsNullOrWhiteSpace(original.ExecutablePath);
        var dialog = new GameEditorWindow("修改游戏信息", original, local, game => viewModel.UpdateGameAsync(id, original, game));
        if (await ShowEditorAsync(dialog))
            await viewModel.RefreshLibraryAsync(id);
    });

    private Task ChangePlayStatusAsync(GameCard card, string status) => RunLibraryActionAsync(async viewModel =>
    {
        await viewModel.SetGamePlayStatusAsync(card.Game.Id, status);
        await viewModel.RefreshLibraryAsync();
    });

    private Task RemoveGamesAsync(GameCard[] cards) => RunLibraryActionAsync(async viewModel =>
    {
        string subject = cards.Length == 1 ? $"「{cards[0].Title}」" : $"选中的 {cards.Length} 项游戏";
        if (!await ConfirmRemovalAsync(subject))
            return;

        await viewModel.RemoveGamesAsync([.. cards.Select(card => card.Game.Id)]);
        await viewModel.RefreshLibraryAsync();
    });

    private Task<bool> ShowEditorAsync(GameEditorWindow editor)
    {
        editor.RequestedThemeVariant = ActualThemeVariant;
        return editor.ShowDialog<bool>(this);
    }

    private async Task RunLibraryActionAsync(Func<MainViewModel, Task> action)
    {
        if (!LibraryCommands.IsEnabled || DataContext is not MainViewModel { IsReady: true } viewModel)
            return;

        LibraryCommands.IsEnabled = LibraryBatchActions.IsEnabled = LibraryGrid.IsEnabled = false;
        viewModel.Error = null;
        try
        {
            await action(viewModel);
        }
        catch (Exception error)
        {
            viewModel.Error = $"无法完成游戏库操作：{error.Message}";
        }
        finally
        {
            LibraryCommands.IsEnabled = LibraryBatchActions.IsEnabled = LibraryGrid.IsEnabled = true;
        }
    }

    private Task<bool> ConfirmRemovalAsync(string subject)
    {
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var confirm = new Button { Content = "从库中移除", Classes = { "danger" } };
        var dialog = new Window
        {
            Title = "从库中移除游戏",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            RequestedThemeVariant = ActualThemeVariant,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"从游戏库移除{subject}？本地游戏、笔记和游玩记录会保留。",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, confirm }
                    }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(this);
    }
}
