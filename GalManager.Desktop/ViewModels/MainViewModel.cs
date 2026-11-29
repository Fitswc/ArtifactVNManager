using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GalManager.Core.Plugins;
using GalManager.Infrastructure.Data;

namespace GalManager.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly LocalDatabases _databases;
    private readonly JsonConfigStore _config;
    private readonly IPluginHost _pluginHost;
    private readonly NavigationPage _library = new("library", "游戏库", "还没有入库的游戏。");
    private readonly NavigationPage _settingsPage = new("settings", "设置", "");
    private readonly int _builtInPageCount;
    private AppSettings _settings = new();
    private CancellationToken _shutdown;

    public MainViewModel(LocalDatabases databases, JsonConfigStore config, IPluginHost pluginHost)
    {
        _databases = databases;
        _config = config;
        _pluginHost = pluginHost;

        Pages =
        [
            _library, new("showcase", "展厅", "还没有展厅媒体。"),
            new("stats", "统计", "还没有游玩记录。"), _settingsPage
        ];
        _builtInPageCount = Pages.Count;
        SelectedPage = _library;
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
    [NotifyPropertyChangedFor(nameof(IsSettings), nameof(IsLibrary), nameof(PageTitle), nameof(PageMessage))]
    public partial NavigationPage? SelectedPage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageMessage))]
    public partial string? SearchText { get; set; }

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
    public bool CanChooseTheme => IsReady && !IsSavingTheme;
    public string? PageTitle => SelectedPage?.Title;
    public string? PageMessage => IsLibrary && !string.IsNullOrWhiteSpace(SearchText)
        ? "没有符合搜索条件的游戏。"
        : SelectedPage?.Message;

    internal async Task InitializeAsync(CancellationToken shutdown)
    {
        if (shutdown.IsCancellationRequested)
            return;
        _shutdown = shutdown;
        try
        {
            _settings = await Task.Run(async () =>
            {
                _databases.InitializeLibrary();
                shutdown.ThrowIfCancellationRequested();
                _databases.InitializeTelemetry();
                await _config.InitializeAsync(shutdown);
                var settings = await _config.ReadSettingsAsync(shutdown);
                await _pluginHost.InitializeAsync(shutdown);
                return settings;
            }, shutdown);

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
            var updated = _settings with { Theme = choice.Id };
            await _config.WriteSettingsAsync(updated, _shutdown);
            _settings = updated;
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
                SelectedPage = _library;
            Pages.RemoveAt(index);
        }

        foreach (var plugin in enabled)
        {
            if (!Pages.Any(page => page.Id == plugin.Id))
                Pages.Add(new(plugin.Id, plugin.NavigationTitle, plugin.Description));
        }
    }

    private void ReportError(string message, Exception error)
    {
        Trace.TraceError(error.ToString());
        Error = $"{message}。{error.Message}";
    }
}

public sealed record NavigationPage(string Id, string Title, string Message);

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
