using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class MainWindow : Window
{
    private readonly List<WorkWindow> _workWindows = [];
    private HomeView? _homeView;
    private LibraryView? _libraryView;
    private SettingsView? _settingsView;

    public MainWindow()
    {
        InitializeComponent();
        // Create built-in views on first use and keep their local state when they detach.
        PageContentHost.DataTemplates.Add(new FuncDataTemplate<HomePage>(static page => page is not null, page =>
        {
            if (_homeView is null || !ReferenceEquals(_homeView.DataContext, page.Model))
                _homeView = new HomeView { DataContext = page.Model };
            return _homeView;
        }));
        PageContentHost.DataTemplates.Add(new FuncDataTemplate<LibraryPage>(static page => page is not null, page =>
        {
            if (_libraryView is null || !ReferenceEquals(_libraryView.DataContext, page.Model))
                _libraryView = new LibraryView { DataContext = page.Model };
            return _libraryView;
        }));
        PageContentHost.DataTemplates.Add(new FuncDataTemplate<SettingsPage>(static page => page is not null, page =>
        {
            if (_settingsView is null || !ReferenceEquals(_settingsView.DataContext, page.Model))
                _settingsView = new SettingsView { DataContext = page.Model };
            return _settingsView;
        }));
    }

    internal Task OpenGameDetailsAsync(MainViewModel model, GameCard card) =>
        model.OpenGameDetailsAsync(card, EditGameAsync, OpenGameDialogAsync);

    internal Task OpenFeaturedDetailsAsync(GameCard card) =>
        RunLibraryActionAsync(model => OpenGameDetailsAsync(model, card));

    internal Task OpenGameDialogAsync(GameCard? target = null) => RunLibraryActionAsync(async viewModel =>
    {
        var (sources, warning) = await viewModel.ReadScraperSourcesAsync();
        var dialog = new AddGameWindow(viewModel, sources, warning, target)
        {
            RequestedThemeVariant = ActualThemeVariant
        };
        await dialog.ShowAsync(this);
        if (dialog.SavedGameId is { } id)
            await viewModel.RefreshLibraryAsync(target is null ? id : null, revealAddedGame: target is null);
    });

    internal Task EditGameAsync(GameCard card) => RunLibraryActionAsync(async viewModel =>
    {
        string id = card.Game.Id;
        var (original, form, storedPresentation, presentation, scraperIds) = await viewModel.ReadGameForEditAsync(card.Game);
        bool local = !string.IsNullOrWhiteSpace(original.InstallDirectory) || !string.IsNullOrWhiteSpace(original.ExecutablePath);
        var dialog = new GameEditorWindow("修改游戏信息", form, local, viewModel, card, storedPresentation,
            presentation, scraperIds,
            (game, editedPresentation, removedBackdrops, editedIds) => viewModel.UpdateGameAsync(
                id, original, form, game, storedPresentation, editedPresentation, editedIds, removedBackdrops));
        dialog.RequestedThemeVariant = ActualThemeVariant;
        await dialog.ShowAsync(this);
        if (dialog.Saved)
        {
            _libraryView?.ExitLibraryBatch(viewModel);
            await viewModel.RefreshLibraryAsync(id);
        }
    });

    internal async Task RunLibraryActionAsync(Func<MainViewModel, Task> action)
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

    internal async Task ShowWorkWindowAsync(WorkWindow window)
    {
        if (PlatformImpl is null)
        {
            window.Close();
            return;
        }

        _workWindows.Add(window);
        try
        {
            await window.ShowUntilClosedAsync();
        }
        finally
        {
            _workWindows.Remove(window);
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_workWindows.Any(window => window.PreventsClosing))
            e.Cancel = true;
        if (e.Cancel)
            return;

        // Work windows have no native owner, so the app closes them explicitly.
        foreach (var window in _workWindows.ToArray())
        {
            if (window.PlatformImpl is not null)
                window.Close();
        }
    }

    internal async Task<bool> ConfirmRemovalAsync(string subject)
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
            CanMinimize = false,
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
        await dialog.ShowUntilClosedAsync(this);
        return confirmed;
    }
}
