using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GalManager.Core.Library;
using GalManager.Core.Plugins;
using GalManager.Infrastructure.Data;
using GalManager.Infrastructure.Metadata;

namespace GalManager.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    public const string LibraryEmptyDescription = "入库后的视觉小说会显示在这里。";

    private readonly LocalDatabases _databases;
    private readonly GameRepository _gameRepository;
    private readonly VndbScraper _vndbScraper;
    private readonly ScraperManager _scrapers;
    private readonly JsonConfigStore _config;
    private readonly IPluginHost _pluginHost;
    private readonly NavigationPage _home = new("home", "主页", "", "FluentIconHomeRegular");
    private readonly NavigationPage _library = new("library", "游戏库", "还没有入库的游戏。", "FluentIconBookOpenRegular");
    private readonly NavigationPage _settingsPage = new("settings", "设置", "", "FluentIconSettingsRegular");
    private readonly int _builtInPageCount;
    private readonly SemaphoreSlim _settingsWrite = new(1);
    private readonly SemaphoreSlim _libraryViewUpdate = new(1);
    private readonly ObservableCollection<BackgroundNotification> _notifications = [];
    private AppSettings _settings = new();
    private CancellationToken _shutdown;
    private string? _libraryPlayStatus;
    private string? _libraryTag;
    private double? _libraryMinimumRating;

    public MainViewModel(LocalDatabases databases, GameRepository gameRepository, JsonConfigStore config,
        IPluginHost pluginHost, ScraperManager scrapers, VndbScraper vndbScraper)
    {
        _databases = databases;
        _gameRepository = gameRepository;
        _vndbScraper = vndbScraper;
        _scrapers = scrapers;
        _config = config;
        _pluginHost = pluginHost;
        Notifications = new ReadOnlyObservableCollection<BackgroundNotification>(_notifications);

        Pages =
        [
            _home, _library,
            new("stats", "统计", "还没有游玩记录。", "FluentIconDataBarVerticalRegular")
        ];
        _builtInPageCount = Pages.Count;
        SelectedPage = _home;
        PluginOptions = pluginHost.Plugins.Select(plugin => new PluginOption(this, plugin.Info)).ToArray();
    }

    public ObservableCollection<NavigationPage> Pages { get; }
    public ObservableCollection<BackgroundActivity> BackgroundActivities { get; } = [];
    public ReadOnlyObservableCollection<BackgroundNotification> Notifications { get; }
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
        nameof(PageTitle), nameof(PageMessage), nameof(SelectedNavigation), nameof(IsHomeShowcase), nameof(ShowsStandardPage))]
    public partial NavigationPage? SelectedPage { get; set; }

    [ObservableProperty] public partial string? SearchText { get; set; }

    [ObservableProperty] public partial string? VndbTokenInput { get; set; }
    [ObservableProperty] public partial string? VndbTokenNotice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGames), nameof(CanBrowseGames), nameof(EmptyTitle), nameof(EmptyDescription))]
    [NotifyCanExecuteChangedFor(nameof(PreviousGameCommand), nameof(NextGameCommand))]
    public partial IReadOnlyList<GameCard> LibraryGames { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisplayedGames))]
    public partial ObservableCollection<GameCard> DisplayedGames { get; private set; } = [];

    [ObservableProperty] public partial GameCard? SelectedLibraryGame { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGameDetails), nameof(IsHomeShowcase), nameof(ShowsStandardPage))]
    public partial GameDetailsViewModel? GameDetails { get; private set; }

    public bool HasGameDetails => GameDetails is not null;

    internal async Task OpenGameDetailsAsync(GameCard card, Func<GameCard, Task> edit, Func<GameCard, Task> search)
    {
        if (GameDetails?.Card.Game.Id == card.Game.Id)
            return;

        var details = new GameDetailsViewModel(this, card, edit, search);
        GameDetails = details;
        await details.RefreshAsync(card);
    }

    [RelayCommand]
    private void CloseGameDetails() => GameDetails = null;

    partial void OnSelectedPageChanged(NavigationPage? value) => CloseGameDetails();

    [ObservableProperty] public partial bool ShowLibraryPlayStatus { get; set; }
    [ObservableProperty] public partial bool DistinguishNonLocalGames { get; set; }
    [ObservableProperty] public partial bool IsLibraryListView { get; set; }
    [ObservableProperty] public partial bool IsLibraryBatchMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryFiltered))]
    public partial bool ShowNonLocalGames { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryFiltered))]
    public partial LibraryInstallationFilter LibraryFilter { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibrarySorted))]
    public partial LibrarySortOrder LibrarySort { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeaturedGame), nameof(FeaturedTags), nameof(FeaturedPlaytime),
        nameof(FeaturedRating), nameof(HasFeaturedPlaytime), nameof(HasFeaturedRating), nameof(HomeArtworkPath))]
    [NotifyCanExecuteChangedFor(nameof(LaunchGameCommand))]
    public partial GameCard? SelectedGame { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHomeVideo), nameof(HomeArtworkPath))]
    public partial string? HomeMediaPath { get; set; }

    [ObservableProperty] public partial string Status { get; set; } = "正在初始化本地存储…";
    [ObservableProperty] public partial string? LibraryNotice { get; set; }
    [ObservableProperty] public partial string? FeaturedDescription { get; private set; }
    [ObservableProperty] public partial ThemeOption? SelectedTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseTheme))]
    public partial bool IsReady { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseTheme))]
    public partial bool IsSavingTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotificationCenterEmpty))]
    public partial bool IsBackgroundActivityRunning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotifications), nameof(ShowsWarningBadge), nameof(IsNotificationCenterEmpty),
        nameof(BackgroundStatusLabel))]
    public partial NotificationSeverity? HighestNotificationSeverity { get; private set; }

    public bool HasNotifications => HighestNotificationSeverity is not null;
    public bool ShowsWarningBadge => HighestNotificationSeverity == NotificationSeverity.Warning;
    public bool IsNotificationCenterEmpty => !HasNotifications && !IsBackgroundActivityRunning;
    public string BackgroundStatusLabel => HighestNotificationSeverity switch
    {
        NotificationSeverity.Error => "通知 · 有错误",
        NotificationSeverity.Warning => "通知 · 有警告",
        _ => "通知"
    };

    [ObservableProperty] public partial ThemeVariant Theme { get; set; } = ThemeVariant.Default;

    public bool IsSettings => SelectedPage == _settingsPage;
    public bool IsLibrary => SelectedPage == _library;
    public bool IsHome => SelectedPage == _home;
    public bool IsHomeShowcase => IsHome && !HasGameDetails;
    public bool ShowsStandardPage => !IsHome && !HasGameDetails;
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

    partial void OnSelectedGameChanged(GameCard? value)
    {
        FeaturedDescription = null;
        if (value is not null)
            _ = LoadFeaturedDescriptionAsync(value);
    }

    private async Task LoadFeaturedDescriptionAsync(GameCard card)
    {
        try
        {
            string? description = await Task.Run(() => _gameRepository.ReadDescription(card.Game.Id), _shutdown);
            if (SelectedGame == card && !_shutdown.IsCancellationRequested && !string.IsNullOrWhiteSpace(description))
                FeaturedDescription = description;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"无法读取主页游戏简介：{error.Message}");
        }
    }
    public string? HomeVideoPath => IsHomeVideo(HomeMediaPath) ? HomeMediaPath : null;
    public bool HasHomeVideo => HomeVideoPath is not null;
    public string? HomeArtworkPath => HasHomeVideo ? SelectedGame?.HeroPath : HomeMediaPath ?? SelectedGame?.HeroPath;
    public bool IsLibraryFiltered => LibraryFilter != LibraryInstallationFilter.All || !ShowNonLocalGames
        || _libraryPlayStatus is not null || _libraryTag is not null || _libraryMinimumRating is not null;
    internal string? LibraryPlayStatus => _libraryPlayStatus;
    internal string? LibraryTag => _libraryTag;
    internal double? LibraryMinimumRating => _libraryMinimumRating;
    public bool IsLibrarySorted => LibrarySort != LibrarySortOrder.Recent;
    public string EmptyTitle => HasGames ? "没有符合条件的游戏" : "还没有入库的游戏";
    public string EmptyDescription => HasGames ? "试试调整搜索或过滤条件。" : "可以添加本地游戏或仅添加记录。";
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
        using var activity = BeginBackgroundActivity("初始化本地存储");
        try
        {
            var (settings, games) = await Task.Run(async () =>
            {
                _databases.InitializeLibrary();
                shutdown.ThrowIfCancellationRequested();
                InitializeTelemetry();
                await _config.InitializeAsync(shutdown);
                var preferences = await _config.ReadSettingsAsync(shutdown);
                await _pluginHost.InitializeAsync(shutdown);
                return (preferences, _databases.ReadLibraryGames(shutdown));
            }, shutdown);

            _settings = settings;
            VndbTokenInput = settings.VndbToken;
            HomeMediaPath = settings.HomeMediaPath is { } mediaPath && Path.IsPathFullyQualified(mediaPath)
                ? mediaPath : null;
            ReplaceLibrary(games);
            SelectedTheme = ThemeOptions.FirstOrDefault(option => option.Id == _settings.Theme) ?? ThemeOptions[0];
            Theme = SelectedTheme.Variant;
            var states = _pluginHost.Plugins;
            for (var index = 0; index < states.Count; index++)
                PluginOptions[index].Apply(states[index].IsEnabled);
            RefreshPluginNavigation(states);
            IsReady = true;
            Status = "本地存储就绪";
#if DEBUG
            Trace.TraceInformation($"{Status}，已载入 {games.Count} 款游戏。");
#endif
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation("初始化本地存储已取消。");
#endif
        }
        catch (Exception error)
        {
            Status = "初始化失败";
            ReportError("无法初始化本地数据", error);
        }
    }

    private void InitializeTelemetry()
    {
        try
        {
            _databases.InitializeTelemetry();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Telemetry is optional: a locked or read-only database must not take the library down with it.
#if DEBUG
            Trace.TraceWarning($"遥测数据库不可用，已跳过：{error.Message}");
#endif
        }
    }

    partial void OnSearchTextChanged(string? value) => ApplySearch();

    partial void OnShowNonLocalGamesChanged(bool value) => ApplySearch();

    [RelayCommand]
    private void SetLibraryFilter(LibraryInstallationFilter filter)
    {
        LibraryFilter = filter;
        ApplySearch();
    }

    [RelayCommand]
    private void SetLibrarySort(LibrarySortOrder sort)
    {
        LibrarySort = sort;
        ApplySearch();
    }

    [RelayCommand]
    private void ToggleLibraryListView() => IsLibraryListView = !IsLibraryListView;

    internal void SetLibraryDetailsFilter(string? status, double? minimumRating, string? tag)
    {
        _libraryPlayStatus = status;
        _libraryMinimumRating = minimumRating;
        _libraryTag = tag;
        OnPropertyChanged(nameof(IsLibraryFiltered));
        ApplySearch();
    }

    private void ApplySearch()
    {
        var selected = SelectedLibraryGame;
        var next = FindDisplayedGames().ToArray();
        if (!DisplayedGames.SequenceEqual(next))
            DisplayedGames = new ObservableCollection<GameCard>(next);
        SelectedLibraryGame = selected is not null && DisplayedGames.Contains(selected) ? selected : null;
    }

    private IEnumerable<GameCard> FindDisplayedGames()
    {
        var query = SearchText?.Trim();
        IEnumerable<GameCard> results = LibraryGames;
        if (!string.IsNullOrEmpty(query))
            results = results.Where(card => card.Matches(query));

        if (!ShowNonLocalGames)
            results = results.Where(card => !card.IsNonLocal);
        if (_libraryPlayStatus is { } status)
            results = results.Where(card => card.Game.Status == status);
        if (_libraryMinimumRating is { } rating)
            results = results.Where(card => card.Game.Rating >= rating);
        if (_libraryTag is { } tag)
            results = results.Where(card => card.Game.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));

        results = LibraryFilter switch
        {
            LibraryInstallationFilter.Installed => results.Where(card => card.Game.LocalStatus == "installed"),
            LibraryInstallationFilter.NotInstalled => results.Where(card => card.Game.LocalStatus is not ("installed" or "missing_path")),
            LibraryInstallationFilter.MissingPath => results.Where(card => card.Game.LocalStatus == "missing_path"),
            _ => results
        };
        return LibrarySort switch
        {
            LibrarySortOrder.Title => results.OrderBy(card => card.Title, StringComparer.CurrentCultureIgnoreCase),
            LibrarySortOrder.Rating => results.OrderByDescending(card => card.Game.Rating),
            LibrarySortOrder.Added => results.OrderByDescending(card => card.Game.CreatedAt, StringComparer.Ordinal),
            _ => results
        };

    }

    private void ReplaceLibrary(IReadOnlyList<LibraryGame> games, string? librarySelectionId = null)
    {
        var homeSelectionId = SelectedGame?.Game.Id;
        librarySelectionId ??= SelectedLibraryGame?.Game.Id;
        LibraryGames = [.. games.Select(game => new GameCard(game))];
        SelectedGame = LibraryGames.FirstOrDefault(card => card.Game.Id == homeSelectionId) ?? LibraryGames.FirstOrDefault();
        ApplySearch();
        SelectedLibraryGame = DisplayedGames.FirstOrDefault(card => card.Game.Id == librarySelectionId);
        if (GameDetails is { } details)
        {
            var card = LibraryGames.FirstOrDefault(item => item.Game.Id == details.Card.Game.Id);
            if (card is null)
                CloseGameDetails();
            else
                _ = details.RefreshAsync(card);
        }
    }

    internal Task<GameDraft> ReadGameForEditAsync(string id) => RunLibraryIoAsync("读取游戏信息", () => _gameRepository.ReadForEdit(id));

    internal Task<LocalGameScan> ScanGamesAsync(string root, CancellationTokenSource cancellation)
    {
        var paths = LibraryGames.Select(card => card.Game.ExecutablePath).OfType<string>().ToArray();
        return RunBackgroundAsync("扫描本地游戏目录", async token =>
        {
            var scan = await Task.Run(() => LocalGameScanner.Scan(root, paths, token), token);
#if DEBUG
            Trace.TraceInformation($"扫描发现 {scan.Candidates.Count} 个启动文件。");
            if (scan.UnreadableDirectories > 0)
                Trace.TraceWarning($"扫描时有 {scan.UnreadableDirectories} 个目录无法读取。");
#endif
            return scan;
        }, cancellation);
    }

    internal Task<IReadOnlyList<string>> ImportScannedGamesAsync(IReadOnlyList<ScannedGameImport> games) =>
        RunLibraryIoAsync("写入批量扫描结果", () => _gameRepository.AddScannedGamesWithMetadata(games));

    internal Task<string?> ReadDescriptionAsync(string id) => RunLibraryIoAsync("读取游戏简介", () => _gameRepository.ReadDescription(id));

    internal Task<string> AddGameAsync(GameDraft game, ScrapedGame? metadata, byte[]? cover) =>
        RunLibraryIoAsync("添加游戏", () => metadata is null ? _gameRepository.Add(game) : _gameRepository.AddScrapedGame(game, metadata, cover));

    internal Task ApplyScrapedMetadataAsync(string id, ScrapedGame metadata, byte[]? cover) =>
        RunLibraryIoAsync("更新刮削资料", () => _gameRepository.ApplyScrapedMetadata(id, metadata, cover));

    internal async Task<(IReadOnlyList<IMetadataScraper> Sources, string? Warning)> ReadScraperSourcesAsync()
    {
        using var activity = BeginBackgroundActivity("读取刮削源配置");
        try
        {
            var sources = await _scrapers.GetSourcesAsync(_shutdown);
#if DEBUG
            Trace.TraceInformation($"已加载 {sources.Count} 个刮削源。");
#endif
            return (sources, null);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            string warning = $"无法读取刮削源配置，已加载内置来源。{error.Message}";
            Notify(warning, NotificationSeverity.Warning);
            return (_scrapers.BuiltInSources, warning);
        }
    }

    internal Task<ScraperSearchResult> SearchMetadataAsync(IMetadataScraper scraper, string title,
        CancellationTokenSource cancellation, bool showActivity = true) =>
        RunBackgroundAsync($"搜索游戏信息 · {scraper.Name} · {title}", async token =>
        {
            var result = await scraper.SearchAsync(title, token);
#if DEBUG
            Trace.TraceInformation($"{scraper.Name} 搜索「{title}」返回 {result.Games.Count} 条结果。");
#endif
            return result;
        }, cancellation, showActivity);

    internal Task<byte[]> DownloadScraperImageAsync(IMetadataScraper scraper, Uri address, bool original,
        CancellationTokenSource cancellation, bool showActivity = true) =>
        RunBackgroundAsync($"下载图片 · {scraper.Name}", token => scraper.DownloadImageAsync(address, original, token), cancellation, showActivity);

    internal async Task<byte[]?> ReadCoverForImportAsync(ScraperSearchRow row, CancellationTokenSource cancellation,
        bool showActivity = true)
    {
        if ((row.Game.CoverThumbnail ?? row.Game.CoverOriginal) is not { } address)
            return null;

        try
        {
            byte[] bytes = await DownloadScraperImageAsync(row.Scraper, address,
                original: row.Game.CoverThumbnail is null, cancellation, showActivity);
            await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using var preview = Bitmap.DecodeToWidth(stream, 300);
            }, cancellation.Token);
            return bytes;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceWarning($"导入封面时下载超时：{row.Source} · {row.Game.Id}");
#endif
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException
                                          or ArgumentException or InvalidOperationException or NotSupportedException)
        {
#if DEBUG
            Trace.TraceWarning($"导入封面失败：{row.Source} · {row.Game.Id}{Environment.NewLine}{error}");
#endif
            return null;
        }
    }

    internal Task<VndbArtworkGallery> GetVndbGalleryAsync(ScrapedGame game, CancellationTokenSource cancellation) =>
        RunBackgroundAsync($"读取 VNDB 图库 · {game.Title}", token => _vndbScraper.GetGalleryAsync(game, token), cancellation);

    internal async Task<byte[]?> ReadDetailsBackdropAsync(string vndbId, CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown, cancellationToken);
        return await _vndbScraper.GetBackdropAsync(vndbId, request.Token);
    }

    internal async Task<string?> SyncVndbPlayStateAsync(LibraryGame game)
    {
        if (game.VndbId is not { } vndbId)
            throw new InvalidOperationException("这款游戏尚未关联 VNDB 条目。");
        if (string.IsNullOrWhiteSpace(_settings.VndbToken))
        {
            Notify("请先在设置中保存带有 listread 权限的 VNDB API Token。", NotificationSeverity.Warning);
            return null;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown);
        VndbPlayState? state;
        using (BeginBackgroundActivity("下载 VNDB 游玩状态", cancellation: request))
        {
            try
            {
                state = await _vndbScraper.ReadPlayStateAsync(vndbId, _settings.VndbToken, request.Token);
                request.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
#if DEBUG
                Trace.TraceInformation("已取消：下载 VNDB 游玩状态");
#endif
                return null;
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("VNDB 查询超时，请重试。");
            }
            catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Notify(error.Message, NotificationSeverity.Warning);
                return null;
            }
            catch (HttpRequestException error) when (error.StatusCode is null)
            {
                throw new InvalidOperationException("无法连接 VNDB，请检查网络后重试。");
            }
        }

        if (state is null or { Status: null, Rating: null })
        {
#if DEBUG
            Trace.TraceInformation($"VNDB {vndbId} 没有可下载的游玩状态或个人评分。");
#endif
            return "VNDB 列表中没有可下载的游玩状态或个人评分。";
        }

        await RunLibraryViewUpdateAsync(async () =>
        {
            await RunLibraryIoAsync("写入 VNDB 游玩状态", () => _gameRepository.ApplyVndbPlayState(game.Id, vndbId, state));
            UpdatePlayState(game.Id, state.Status, state.Rating);
        });
        return state switch
        {
            { Status: null } => "已下载 VNDB 个人评分。",
            { Rating: null } => "已下载 VNDB 游玩状态。",
            _ => "已下载 VNDB 游玩状态和个人评分。"
        };
    }

    internal Task UpdateGameAsync(string id, GameDraft original, GameDraft game) =>
        RunLibraryIoAsync("保存游戏信息", () => _gameRepository.Update(id, original, game));

    internal Task SetGamePlayStatusAsync(string id, string status) => RunLibraryViewUpdateAsync(async () =>
    {
        await RunLibraryIoAsync("更新游玩状态", () => _gameRepository.SetPlayStatus(id, status));
        UpdatePlayState(id, status, rating: null);
    });

    private void UpdatePlayState(string id, string? status, double? rating)
    {
        if (LibraryGames.FirstOrDefault(game => game.Game.Id == id) is not { } card)
            return;

        var previous = card.Game;
        card.ApplyPlayState(status ?? previous.Status, rating ?? previous.Rating);
        bool ratingChanged = !Nullable.Equals(previous.Rating, card.Game.Rating);
        if (ratingChanged && SelectedGame == card)
        {
            OnPropertyChanged(nameof(FeaturedRating));
            OnPropertyChanged(nameof(HasFeaturedRating));
        }

        bool affectsFilter = previous.Status != card.Game.Status && _libraryPlayStatus is not null;
        bool affectsRating = ratingChanged && (_libraryMinimumRating is not null || LibrarySort == LibrarySortOrder.Rating);
        if (!affectsFilter && !affectsRating)
            return;

        int oldIndex = DisplayedGames.IndexOf(card);
        int newIndex = Array.IndexOf(FindDisplayedGames().ToArray(), card);
        if (oldIndex == newIndex)
            return;

        bool hadGames = HasDisplayedGames;
        var selected = SelectedLibraryGame;
        if (oldIndex < 0)
            DisplayedGames.Insert(newIndex, card);
        else if (newIndex < 0)
            DisplayedGames.RemoveAt(oldIndex);
        else
            DisplayedGames.Move(oldIndex, newIndex);

        SelectedLibraryGame = selected is not null && DisplayedGames.Contains(selected) ? selected : null;
        if (hadGames != HasDisplayedGames)
            OnPropertyChanged(nameof(HasDisplayedGames));
    }

    internal Task RemoveGamesAsync(IReadOnlyList<string> ids) =>
        RunLibraryIoAsync("从游戏库移除游戏", () => _gameRepository.RemoveMany(ids));

    private Task<T> RunLibraryIoAsync<T>(string title, Func<T> operation) =>
        RunBackgroundAsync(title, token => Task.Run(operation, token));

    private Task RunLibraryIoAsync(string title, Action operation) => RunLibraryIoAsync(title, () =>
    {
        operation();
        return true;
    });

    private async Task<T> RunBackgroundAsync<T>(string title, Func<CancellationToken, Task<T>> operation,
        CancellationTokenSource? cancellation = null, bool showActivity = true)
    {
        using var request = cancellation is null ? null : CancellationTokenSource.CreateLinkedTokenSource(_shutdown, cancellation.Token);
        var token = request?.Token ?? _shutdown;
        using var activity = showActivity ? BeginBackgroundActivity(title, cancellation: cancellation) : null;
#if DEBUG
        if (!showActivity)
            Trace.TraceInformation($"开始：{title}");
#endif
        try
        {
            var result = await operation(token);
            request?.Token.ThrowIfCancellationRequested();
#if DEBUG
            Trace.TraceInformation($"完成：{title}");
#endif
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation($"已取消：{title}");
#endif
            throw;
        }
        catch (Exception error)
        {
#if DEBUG
            Trace.TraceError($"失败：{title}{Environment.NewLine}{error}");
#endif
            AddNotification(error.Message, NotificationSeverity.Error);
            throw;
        }
    }

    internal BackgroundActivity BeginBackgroundActivity(string title, int? total = null, CancellationTokenSource? cancellation = null)
    {
#if DEBUG
        Trace.TraceInformation($"开始：{title}");
#endif
        var activity = new BackgroundActivity(this, title, total, cancellation);
        BackgroundActivities.Add(activity);
        IsBackgroundActivityRunning = true;
        return activity;
    }

    internal void EndBackgroundActivity(BackgroundActivity activity)
    {
        BackgroundActivities.Remove(activity);
        IsBackgroundActivityRunning = BackgroundActivities.Count != 0;
    }

    private async Task RunLibraryViewUpdateAsync(Func<Task> update)
    {
        await _libraryViewUpdate.WaitAsync();
        try
        {
            await update();
        }
        finally
        {
            _libraryViewUpdate.Release();
        }
    }

    internal Task RefreshLibraryAsync(string? selectedId = null, bool revealAddedGame = false) => RunLibraryViewUpdateAsync(async () =>
    {
        try
        {
            var games = await RunLibraryIoAsync("刷新游戏库", () => _databases.ReadLibraryGames(_shutdown));
            if (revealAddedGame)
            {
                SearchText = null;
                LibraryFilter = LibraryInstallationFilter.All;
                SetLibraryDetailsFilter(null, null, null);
                if (games.Any(game => game.Id == selectedId && GameCard.IsNonLocalGame(game)))
                    ShowNonLocalGames = true;
            }
            ReplaceLibrary(games, selectedId);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError("无法刷新游戏库", error);
        }
    });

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
    private void OpenLibrary()
    {
        CloseGameDetails();
        SelectedPage = _library;
    }

    [RelayCommand]
    private void OpenSettings() => SelectedPage = _settingsPage;

    private bool CanLaunchGame() => SelectedGame?.CanLaunch == true;

    [RelayCommand(CanExecute = nameof(CanLaunchGame))]
    private Task LaunchGameAsync() => LaunchLibraryGameAsync(SelectedGame);

    internal async Task LaunchLibraryGameAsync(GameCard? card)
    {
        if (card is not { CanLaunch: true } selected)
            return;

        var game = selected.Game;
        var executable = game.ExecutablePath!;
#if DEBUG
        Trace.TraceInformation($"启动游戏：{game.Title} · {game.Id}");
#endif
        try
        {
            if (LocalGameExecutable.CurrentStatus(game.InstallDirectory, executable) == "missing_path")
            {
                await RefreshLibraryAsync();
                Notify("游戏路径已失效，请在游戏库中重新绑定启动文件。", NotificationSeverity.Warning);
                return;
            }

            var workingDirectory = game.InstallDirectory is { Length: > 0 } install
                && Path.IsPathFullyQualified(install) && Directory.Exists(install)
                    ? install : Path.GetDirectoryName(executable)!;
            using var process = Process.Start(new ProcessStartInfo(executable, game.LaunchArguments ?? "")
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = LocalGameExecutable.IsAppBundle(executable)
            });
#if DEBUG
            Trace.TraceInformation($"已发出游戏启动请求：{game.Title} · {game.Id}");
#endif
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (LocalGameExecutable.CurrentStatus(game.InstallDirectory, executable) == "missing_path")
                await RefreshLibraryAsync();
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
        using var activity = BeginBackgroundActivity("保存主题设置");
        IsSavingTheme = true;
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

    [RelayCommand]
    private async Task SaveVndbTokenAsync()
    {
        VndbTokenNotice = null;
        string? token = VndbTokenInput?.Trim();
        if (!string.IsNullOrEmpty(token) && token.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
        {
            Notify("VNDB API Token 格式无效。", NotificationSeverity.Warning);
            return;
        }

        try
        {
            await SaveSettingsAsync(settings => settings with { VndbToken = string.IsNullOrEmpty(token) ? null : token });
            VndbTokenNotice = string.IsNullOrEmpty(token) ? "VNDB Token 已移除。" : "VNDB Token 已保存。";
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportError("无法保存 VNDB Token", error);
        }
    }

    [RelayCommand]
    private void OpenScrapersConfig()
    {
        try
        {
            var startInfo = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("notepad.exe") { ArgumentList = { _config.ScrapersPath } }
                : new ProcessStartInfo(_config.ScrapersPath) { UseShellExecute = true };
            using var process = Process.Start(startInfo);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            ReportError("无法打开刮削源配置", error);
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
#if DEBUG
            Trace.TraceInformation("设置已保存。");
#endif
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
        using var activity = BeginBackgroundActivity("更新插件状态");
        try
        {
            await Task.Run(() => _pluginHost.SetEnabledAsync(option.Info.Id, enabled, _shutdown), _shutdown);
#if DEBUG
            Trace.TraceInformation($"插件 {option.Info.Id} 已{(enabled ? "启用" : "停用")}。");
#endif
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
                Pages.Add(new(plugin.Id, plugin.NavigationTitle, plugin.Description, "FluentIconPuzzlePieceRegular"));
        }
    }

    private void ReportError(string message, Exception error)
    {
        Trace.TraceError($"{message}{Environment.NewLine}{error}");
        AddNotification($"{message}。{error.Message}", NotificationSeverity.Error);
    }

    internal void Notify(string message, NotificationSeverity severity = NotificationSeverity.Error)
    {
#if DEBUG
        if (severity == NotificationSeverity.Warning)
            Trace.TraceWarning(message);
        else
            Trace.TraceError(message);
#endif
        AddNotification(message, severity);
    }

    private void AddNotification(string message, NotificationSeverity severity)
    {
        var notification = new BackgroundNotification(message, severity);
        if (_notifications.Contains(notification))
            return;

        int index = _notifications.TakeWhile(entry => entry.Severity > severity).Count();
        _notifications.Insert(index, notification);
        HighestNotificationSeverity = _notifications[0].Severity;
    }

    [RelayCommand]
    private void ClearNotifications()
    {
        _notifications.Clear();
        HighestNotificationSeverity = null;
    }
}

public enum LibraryInstallationFilter
{
    All,
    Installed,
    NotInstalled,
    MissingPath
}

public enum LibrarySortOrder
{
    Recent,
    Title,
    Rating,
    Added
}

public sealed record NavigationPage(string Id, string Title, string Message, string IconResourceKey);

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
