using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GalManager.Core.Plugins;
using GalManager.Infrastructure.Data;

namespace GalManager.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    public const string LibraryEmptyDescription = "入库后的视觉小说会显示在这里。";

    private readonly LocalDatabases _databases;
    private readonly JsonConfigStore _config;
    private readonly IPluginHost _pluginHost;
    private readonly NavigationPage _home = new("home", "主页", "", SemiIcons.IconHomeStroked);
    private readonly NavigationPage _library = new("library", "游戏库", "还没有入库的游戏。", SemiIcons.IconBookOpenStroked);
    private readonly NavigationPage _settingsPage = new("settings", "设置", "", SemiIcons.IconSettingStroked);
    private readonly int _builtInPageCount;
    private readonly SemaphoreSlim _settingsWrite = new(1);
    private AppSettings _settings = new();
    private CancellationToken _shutdown;

    public MainViewModel(LocalDatabases databases, JsonConfigStore config, IPluginHost pluginHost)
    {
        _databases = databases;
        _config = config;
        _pluginHost = pluginHost;

        Pages =
        [
            _home, _library,
            new("stats", "统计", "还没有游玩记录。", SemiIcons.IconBarChartVStroked)
        ];
        _builtInPageCount = Pages.Count;
        SelectedPage = _home;
        PluginOptions = pluginHost.Plugins.Select(plugin => new PluginOption(this, plugin.Info)).ToArray();
    }

    public ObservableCollection<NavigationPage> Pages { get; }
    public PluginOption[] PluginOptions { get; }
    public bool HasPlugins => PluginOptions.Length != 0;
    public ThemeOption[] ThemeOptions { get; } =
    [
        new("system", "跟随系统", ThemeVariant.Default),
        new("light", "浅色", ThemeVariant.Light),
        new("dark", "深色", ThemeVariant.Dark)
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettings), nameof(IsLibrary), nameof(IsHome), nameof(IsOtherPage),
        nameof(PageTitle), nameof(PageMessage), nameof(SelectedNavigation))]
    public partial NavigationPage? SelectedPage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageMessage), nameof(EmptyTitle), nameof(EmptyDescription))]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGames), nameof(CanBrowseGames))]
    [NotifyCanExecuteChangedFor(nameof(PreviousGameCommand), nameof(NextGameCommand))]
    public partial IReadOnlyList<GameCard> LibraryGames { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisplayedGames))]
    public partial IReadOnlyList<GameCard> DisplayedGames { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeaturedGame), nameof(FeaturedTags), nameof(FeaturedPlaytime),
        nameof(FeaturedRating), nameof(HasFeaturedPlaytime), nameof(HasFeaturedRating), nameof(HomeArtworkPath))]
    [NotifyCanExecuteChangedFor(nameof(LaunchGameCommand))]
    public partial GameCard? SelectedGame { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHomeVideo), nameof(HomeArtworkPath))]
    public partial string? HomeMediaPath { get; set; }

    [ObservableProperty] public partial string Status { get; set; } = "正在初始化本地存储…";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial ThemeOption? SelectedTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseTheme))]
    public partial bool IsReady { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseTheme))]
    public partial bool IsSavingTheme { get; set; }

    [ObservableProperty] public partial ThemeVariant Theme { get; set; } = ThemeVariant.Default;

    public bool IsSettings => SelectedPage == _settingsPage;
    public bool IsLibrary => SelectedPage == _library;
    public bool IsHome => SelectedPage == _home;
    public bool IsOtherPage => !IsHome && !IsLibrary && !IsSettings;
    public bool HasGames => LibraryGames.Count > 0;
    public bool HasDisplayedGames => DisplayedGames.Count > 0;
    public bool CanBrowseGames => LibraryGames.Count > 1;
    public bool HasFeaturedGame => SelectedGame is not null;
    public string[] FeaturedTags => SelectedGame?.Tags ?? [];
    public string? FeaturedPlaytime => SelectedGame?.Playtime;
    public string? FeaturedRating => SelectedGame?.Rating;
    public bool HasFeaturedPlaytime => FeaturedPlaytime is not null;
    public bool HasFeaturedRating => FeaturedRating is not null;
    public string? HomeVideoPath => IsHomeVideo(HomeMediaPath) ? HomeMediaPath : null;
    public bool HasHomeVideo => HomeVideoPath is not null;
    public string? HomeArtworkPath => HasHomeVideo ? SelectedGame?.HeroPath : HomeMediaPath ?? SelectedGame?.HeroPath;
    public string EmptyTitle => string.IsNullOrWhiteSpace(SearchText) ? "还没有入库的游戏" : "没有符合搜索条件的游戏";
    public string EmptyDescription => string.IsNullOrWhiteSpace(SearchText)
        ? LibraryEmptyDescription : "试试其他游戏名、开发商或标签。";
    public bool CanChooseTheme => IsReady && !IsSavingTheme;
    public string? PageTitle => IsHome ? "今天玩点什么" : SelectedPage?.Title;
    public string? PageMessage => SelectedPage?.Message;

    public NavigationPage? SelectedNavigation
    {
        get => IsSettings ? null : SelectedPage;
        set
        {
            if (value is not null)
                SelectedPage = value;
        }
    }

    internal async Task InitializeAsync(CancellationToken shutdown)
    {
        if (shutdown.IsCancellationRequested)
            return;
        _shutdown = shutdown;
        try
        {
            var (settings, games) = await Task.Run(async () =>
            {
                _databases.InitializeLibrary();
                shutdown.ThrowIfCancellationRequested();
                _databases.InitializeTelemetry();
                await _config.InitializeAsync(shutdown);
                var preferences = await _config.ReadSettingsAsync(shutdown);
                await _pluginHost.InitializeAsync(shutdown);
                return (preferences, _databases.ReadLibraryGames(shutdown));
            }, shutdown);

            _settings = settings;
            HomeMediaPath = settings.HomeMediaPath is { } mediaPath && Path.IsPathFullyQualified(mediaPath)
                ? mediaPath : null;
            LibraryGames = [.. games.Select(game => new GameCard(game))];
            SelectedGame = LibraryGames.FirstOrDefault();
            ApplySearch();
            SelectedTheme = ThemeOptions.FirstOrDefault(option => option.Id == _settings.Theme) ?? ThemeOptions[0];
            Theme = SelectedTheme.Variant;
            var states = _pluginHost.Plugins;
            for (var index = 0; index < states.Count; index++)
                PluginOptions[index].Apply(states[index].IsEnabled);
            RefreshPluginNavigation(states);
            IsReady = true;
            Status = "本地存储就绪";
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Status = "初始化失败";
            ReportError("无法初始化本地数据", error);
        }
    }

    partial void OnSearchTextChanged(string? value) => ApplySearch();

    private void ApplySearch()
    {
        var query = SearchText?.Trim();
        DisplayedGames = string.IsNullOrEmpty(query)
            ? LibraryGames : [.. LibraryGames.Where(game => game.Matches(query))];
    }

    [RelayCommand(CanExecute = nameof(CanBrowseGames))]
    private void PreviousGame() => MoveFeaturedGame(-1);

    [RelayCommand(CanExecute = nameof(CanBrowseGames))]
    private void NextGame() => MoveFeaturedGame(1);

    private void MoveFeaturedGame(int step)
    {
        var games = LibraryGames;
        if (games.Count < 2)
            return;

        for (int index = 0; index < games.Count; index++)
        {
            if (games[index] != SelectedGame)
                continue;

            SelectedGame = games[(index + step + games.Count) % games.Count];
            return;
        }

        SelectedGame = games[step > 0 ? 0 : games.Count - 1];
    }

    [RelayCommand]
    private void OpenLibrary() => SelectedPage = _library;

    [RelayCommand]
    private void OpenSettings() => SelectedPage = _settingsPage;

    private bool CanLaunchGame() => SelectedGame?.CanLaunch == true;

    [RelayCommand(CanExecute = nameof(CanLaunchGame))]
    private void LaunchGame()
    {
        if (SelectedGame is not { CanLaunch: true } selected)
            return;

        Error = null;
        var game = selected.Game;
        var executable = game.ExecutablePath!;
        try
        {
            if (!File.Exists(executable))
                throw new FileNotFoundException("游戏启动文件不存在。");

            var workingDirectory = game.InstallDirectory is { Length: > 0 } install
                && Path.IsPathFullyQualified(install) && Directory.Exists(install)
                ? install : Path.GetDirectoryName(executable)!;
            using var process = Process.Start(new ProcessStartInfo(executable, game.LaunchArguments ?? "")
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            });
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ReportError("无法启动游戏", error);
        }
    }

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (IsReady && !IsSavingTheme && value is not null && value.Id != _settings.Theme)
            SaveThemeCommand.Execute(value);
    }

    [RelayCommand]
    private async Task SaveThemeAsync(ThemeOption choice)
    {
        IsSavingTheme = true;
        Error = null;
        var previousTheme = Theme;
        Theme = choice.Variant;
        try
        {
            await SaveSettingsAsync(settings => settings with { Theme = choice.Id });
        }
        catch (Exception error)
        {
            Theme = previousTheme;
            SelectedTheme = ThemeOptions.FirstOrDefault(option => option.Id == _settings.Theme) ?? ThemeOptions[0];
            ReportError("无法保存主题设置", error);
        }
        finally
        {
            IsSavingTheme = false;
        }
    }

    private async Task SaveSettingsAsync(Func<AppSettings, AppSettings> update)
    {
        await _settingsWrite.WaitAsync(_shutdown);
        try
        {
            var updated = update(_settings);
            await _config.WriteSettingsAsync(updated, _shutdown);
            _settings = updated;
        }
        finally
        {
            _settingsWrite.Release();
        }
    }

    internal static bool IsHomeVideo(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is
        ".mp4" or ".m4v" or ".webm" or ".mkv" or ".mov" or ".avi";

    internal async Task SetPluginEnabledAsync(PluginOption option, bool enabled)
    {
        Error = null;
        try
        {
            await Task.Run(() => _pluginHost.SetEnabledAsync(option.Info.Id, enabled, _shutdown), _shutdown);
        }
        catch (Exception error)
        {
            ReportError("无法切换插件", error);
        }
        finally
        {
            var states = _pluginHost.Plugins;
            option.Apply(states.Single(state => state.Info.Id == option.Info.Id).IsEnabled);
            RefreshPluginNavigation(states);
        }
    }

    private void RefreshPluginNavigation(IReadOnlyList<PluginState> states)
    {
        var enabled = states.Where(state => state.IsEnabled).Select(state => state.Info).ToArray();
        for (var index = Pages.Count - 1; index >= _builtInPageCount; index--)
        {
            var page = Pages[index];
            if (enabled.Any(plugin => plugin.Id == page.Id))
                continue;

            if (SelectedPage == page)
                SelectedPage = _home;
            Pages.RemoveAt(index);
        }

        foreach (var plugin in enabled)
        {
            if (!Pages.Any(page => page.Id == plugin.Id))
                Pages.Add(new(plugin.Id, plugin.NavigationTitle, plugin.Description, SemiIcons.IconPuzzle));
        }
    }

    private void ReportError(string message, Exception error)
    {
        Trace.TraceError(error.ToString());
        Error = $"{message}。{error.Message}";
    }
}

public sealed record NavigationPage(string Id, string Title, string Message, Geometry Icon);

public sealed record ThemeOption(string Id, string Label, ThemeVariant Variant);

public sealed partial class PluginOption(MainViewModel shell, PluginInfo info) : ViewModelBase
{
    private bool _isEnabled;

    public PluginInfo Info { get; } = info;

    [ObservableProperty] public partial bool IsChanging { get; set; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (shell.IsReady && !IsChanging && value != _isEnabled)
                _ = ChangeAsync(value);
        }
    }

    internal void Apply(bool enabled) => SetProperty(ref _isEnabled, enabled, nameof(IsEnabled));

    private async Task ChangeAsync(bool enabled)
    {
        IsChanging = true;
        Apply(enabled);
        try
        {
            await shell.SetPluginEnabledAsync(this, enabled);
        }
        finally
        {
            IsChanging = false;
        }
    }
}
