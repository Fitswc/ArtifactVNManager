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
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class MainWindow : Window
{
    public static TimeSpan LibrarySearchTransitionDuration { get; } = TimeSpan.FromMilliseconds(160);

    private bool _librarySearchOpen;
    private int _librarySearchTransition;

    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnNotificationFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel model)
            model.MarkNotificationsRead();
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

    private async void AddGame(object? sender, RoutedEventArgs e) => await OpenGameDialogAsync();

    private Task OpenGameDialogAsync(GameCard? target = null) => RunLibraryActionAsync(async viewModel =>
    {
        var (sources, warning) = await viewModel.ReadScraperSourcesAsync();
        var dialog = new AddGameWindow(viewModel, sources, warning, target)
        {
            RequestedThemeVariant = ActualThemeVariant
        };
        await dialog.ShowOwnedAsync(this);
        if (dialog.SavedGameId is { } id)
            await viewModel.RefreshLibraryAsync(target is null ? id : null, revealAddedGame: target is null);
    });

    private async void ScanLibrary(object? sender, RoutedEventArgs e) => await RunLibraryActionAsync(async viewModel =>
    {
        var dialog = new LibraryScanWindow(viewModel) { RequestedThemeVariant = ActualThemeVariant };
        await dialog.ShowOwnedAsync(this);
        if (dialog.ImportResult is not { } result)
            return;
        if (result.Ids.Count != 0)
            await viewModel.RefreshLibraryAsync(result.Ids[0], revealAddedGame: true);

        int duplicates = result.Requested - result.Ids.Count;
        string message = duplicates == 0 ? $"已添加 {result.Ids.Count} 款游戏。"
            : $"已添加 {result.Ids.Count} 款游戏，跳过 {duplicates} 个重复条目。";
        if (result is { HasUncachedCovers: true, Ids.Count: > 0 })
            message += "部分封面暂未缓存。";
        // Reported through the notification ring so the library pane keeps no stale status line.
        viewModel.Notify(message, NotificationSeverity.Information);
    });

    private async void RefreshLibrary(object? sender, RoutedEventArgs e) =>
        await RunLibraryActionAsync(viewModel => viewModel.RefreshLibraryAsync());

    private void PopulateLibraryFilters(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel library)
            return;

        LibraryStatusFilter.Items.Clear();
        AddChoice(LibraryStatusFilter, "全部状态", library.LibraryPlayStatus is null,
            () => library.SetLibraryDetailsFilter(null, library.LibraryMinimumRating, library.LibraryTag));
        foreach (var status in PlayState.Options)
            AddChoice(LibraryStatusFilter, status.Label, library.LibraryPlayStatus == status.Id,
                () => library.SetLibraryDetailsFilter(status.Id, library.LibraryMinimumRating, library.LibraryTag));

        LibraryRatingFilter.Items.Clear();
        AddChoice(LibraryRatingFilter, "全部评分", library.LibraryMinimumRating is null,
            () => library.SetLibraryDetailsFilter(library.LibraryPlayStatus, null, library.LibraryTag));
        foreach (double score in new[] { 7.0, 8.0, 9.0 })
            AddChoice(LibraryRatingFilter, $"{score} 分及以上", library.LibraryMinimumRating == score,
                () => library.SetLibraryDetailsFilter(library.LibraryPlayStatus, score, library.LibraryTag));

        LibraryTagFilter.Items.Clear();
        AddChoice(LibraryTagFilter, "全部标签", library.LibraryTag is null,
            () => library.SetLibraryDetailsFilter(library.LibraryPlayStatus, library.LibraryMinimumRating, null));
        var tags = library.LibraryGames.SelectMany(card => card.Game.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(tag => tag, StringComparer.CurrentCulture);
        foreach (var tag in tags)
            AddChoice(LibraryTagFilter, tag, string.Equals(library.LibraryTag, tag, StringComparison.OrdinalIgnoreCase),
                () => library.SetLibraryDetailsFilter(library.LibraryPlayStatus, library.LibraryMinimumRating, tag));
    }

    private static void AddChoice(MenuItem parent, string label, bool selected, Action choose)
    {
        var choice = new MenuItem { Header = label, IsChecked = selected, ToggleType = MenuItemToggleType.Radio };
        choice.Click += (_, _) => choose();
        parent.Items.Add(choice);
    }

    private void BeginLibraryBatch(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { IsLibraryBatchMode: false } viewModel)
            return;

        LibraryGrid.UnselectAll();
        LibraryGrid.SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        viewModel.IsLibraryBatchMode = true;
        UpdateLibraryBatchActions();
        LibraryGrid.Focus();
    }

    private void EndLibraryBatch(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
            ExitLibraryBatch(viewModel);
    }

    private void ExitLibraryBatch(MainViewModel viewModel)
    {
        if (!viewModel.IsLibraryBatchMode)
            return;

        LibraryGrid.UnselectAll();
        LibraryGrid.SelectionMode = SelectionMode.Single;
        viewModel.IsLibraryBatchMode = false;
    }

    private void UpdateLibraryBatchActions(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source == LibraryGrid)
            UpdateLibraryBatchActions();
    }

    private void UpdateLibraryBatchActions()
    {
        int count = LibraryGrid.SelectedItems?.Count ?? 0;
        LibraryBatchCount.Text = $"已选 {count} 项";
        LibraryBatchEdit.IsEnabled = count == 1;
        LibraryBatchRemove.IsEnabled = count > 0;
        LibraryBatchSelectAll.IsEnabled = count < LibraryGrid.ItemCount;
        LibraryBatchSelectNone.IsEnabled = count > 0;
    }

    private void SelectAllLibraryGames(object? sender, RoutedEventArgs e)
    {
        LibraryGrid.SelectAll();
        UpdateLibraryBatchActions();
    }

    private void ClearLibrarySelection(object? sender, RoutedEventArgs e)
    {
        LibraryGrid.UnselectAll();
        UpdateLibraryBatchActions();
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

    private async void OpenGameDetailsFromPointer(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is GameCard card)
            await OpenGameDetailsAsync(card);
    }

    private async void OpenGameDetailsFromKeyboard(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && LibraryGrid.SelectedItem is GameCard card
            && DataContext is MainViewModel { IsLibraryBatchMode: false })
        {
            e.Handled = true;
            await OpenGameDetailsAsync(card);
        }
    }

    private Task OpenGameDetailsAsync(GameCard card) => DataContext is MainViewModel { IsReady: true, IsLibraryBatchMode: false } library
        ? library.OpenGameDetailsAsync(card, EditGameAsync, target => OpenGameDialogAsync(target))
        : Task.CompletedTask;

    internal Task OpenFeaturedDetailsAsync(GameCard card) =>
        RunLibraryActionAsync(library => library.OpenGameDetailsAsync(card, EditGameAsync, OpenGameDialogAsync));

    private void OpenGameContextMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (!LibraryCommands.IsEnabled || !LibraryGrid.IsEnabled || DataContext is not MainViewModel { IsReady: true }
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

        var details = GameMenuItem("查看详情", "FluentIconBookOpenRegular", () => OpenGameDetailsAsync(card));
        details.IsVisible = DataContext is MainViewModel { IsLibraryBatchMode: false };

        var edit = GameMenuItem("修改游戏信息", "FluentIconEditRegular", () => EditGameAsync(card));

        var search = GameMenuItem("搜索游戏信息", "FluentIconSearchRegular", () => OpenGameDialogAsync(card));
        var syncVndb = GameMenuItem("下载 VNDB 游玩状态", "FluentIconArrowDownloadRegular",
            () => RunLibraryActionAsync(async viewModel =>
            {
                if (await viewModel.SyncVndbPlayStateAsync(card.Game) is { } notice)
                    viewModel.Notify(notice, NotificationSeverity.Information);
            }));
        syncVndb.IsVisible = card.Game.VndbId is not null;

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

        var remove = GameMenuItem("从库中移除游戏", "FluentIconDeleteRegular", () => RemoveGamesAsync([card]));

        var menu = new ContextMenu
        {
            Placement = e.TryGetPosition(container, out _) ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft,
            Items = { details, status, edit, search, syncVndb, open, remove }
        };
        e.Handled = true;
        menu.Open(container);
    }

    private static MenuItem GameMenuItem(string title, string iconResourceKey, Func<Task>? execute = null)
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
        if (execute is not null)
            item.Click += async (_, _) => await execute();
        return item;
    }

    private Task EditGameAsync(GameCard card) => RunLibraryActionAsync(async viewModel =>
    {
        string id = card.Game.Id;
        var (original, form) = await viewModel.ReadGameForEditAsync(id);
        bool local = !string.IsNullOrWhiteSpace(original.InstallDirectory) || !string.IsNullOrWhiteSpace(original.ExecutablePath);
        var dialog = new GameEditorWindow("修改游戏信息", form, local,
            game => viewModel.UpdateGameAsync(id, original, form, game));
        dialog.RequestedThemeVariant = ActualThemeVariant;
        await dialog.ShowOwnedAsync(this);
        if (dialog.Saved)
        {
            ExitLibraryBatch(viewModel);
            await viewModel.RefreshLibraryAsync(id);
        }
    });

    private Task ChangePlayStatusAsync(GameCard card, string status) => RunLibraryActionAsync(viewModel => viewModel.SetGamePlayStatusAsync(card.Game.Id, status));

    private Task RemoveGamesAsync(GameCard[] cards) => RunLibraryActionAsync(async viewModel =>
    {
        string subject = cards.Length == 1 ? $"「{cards[0].Title}」" : $"选中的 {cards.Length} 项游戏";
        if (!await ConfirmRemovalAsync(subject))
            return;

        try
        {
            await viewModel.RemoveGamesAsync([.. cards.Select(card => card.Game.Id)]);
            ExitLibraryBatch(viewModel);
        }
        finally
        {
            UpdateLibraryBatchActions();
        }
    });

    private async Task RunLibraryActionAsync(Func<MainViewModel, Task> action)
    {
        if (DataContext is not MainViewModel { IsReady: true } viewModel)
            return;

        try
        {
            await action(viewModel);
        }
        catch (Exception error)
        {
            viewModel.Notify(error.Message);
        }
    }

    private async Task<bool> ConfirmRemovalAsync(string subject)
    {
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var confirm = new Button { Content = "从库中移除", Classes = { "danger" } };
        var dialog = new Window
        {
            Classes = { "mica" },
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
                        Text = $"从游戏库移除{subject}？这也会删除对应的应用数据文件夹。文件夹之外的游戏文件和游玩记录会保留。",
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
        bool confirmed = false;
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        };
        await dialog.ShowOwnedAsync(this);
        return confirmed;
    }
}
