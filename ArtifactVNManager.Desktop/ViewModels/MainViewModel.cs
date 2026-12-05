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
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Core.Plugins;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.Views;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    public const string LibraryEmptyDescription = "入库后的游戏会显示在这里。";

    private readonly LocalDatabases _databases;
    private readonly GameRepository _gameRepository;
    private readonly VndbScraper _vndbScraper;
    private readonly SteamStoreClient _steamStore;
    private readonly OpeningVideos _openingVideos;
    private readonly VndbArtworkStore _vndbArtwork;
    private readonly DownloadSlots _imageDownloads = new(AppSettings.DefaultImageDownloadConcurrency);
    private readonly Dictionary<(string GameId, string VndbId), Task<LocalVndbArtwork>> _vndbArtworkRequests = [];
    private readonly ScraperManager _scrapers;
    private readonly JsonConfigStore _config;
    private readonly IPluginHost _pluginHost;
    private readonly NavigationPage _home = new("home", "主页", "", "FluentIconHomeRegular");
    private readonly NavigationPage _library = new("library", "游戏库", "还没有入库的游戏。", "FluentIconBookOpenRegular");
    private readonly NavigationPage _settingsPage = new("settings", "设置", "", "FluentIconSettingsRegular");
    private readonly HomePage _homeContent;
    private readonly LibraryPage _libraryContent;
    private readonly SettingsPage _settingsContent;
    private NavigationPage? _selectedPage;
    private CancellationTokenSource? _detailsNavigation;
    private readonly int _builtInPageCount;
    private readonly SemaphoreSlim _settingsWrite = new(1);
    private readonly SemaphoreSlim _libraryViewUpdate = new(1);
    private readonly ObservableCollection<BackgroundNotification> _notifications = [];
    private AppSettings _settings = new();
    private CancellationToken _shutdown;
    private string? _featuredVndbArtwork;

    private const int ArtworkRetryAttempts = 3;
    private const string RetryArtworkLabel = "重试 VNDB 图片下载";

    // Resolved once per selection change: FindOpeningVideo walks the game directory, and the home
    // bindings used to re-query it several times per notification.
    private string? _featuredOpeningVideo;
    private string? _libraryPlayStatus;
    private string? _libraryTag;
    private double? _libraryMinimumRating;

    public MainViewModel(LocalDatabases databases, GameRepository gameRepository, JsonConfigStore config,
        IPluginHost pluginHost, ScraperManager scrapers, VndbScraper vndbScraper,
        OpeningVideos openingVideos, SteamStoreClient steamStore)
    {
        _databases = databases;
        _gameRepository = gameRepository;
        _vndbScraper = vndbScraper;
        _openingVideos = openingVideos;
        _steamStore = steamStore;
        _vndbArtwork = new VndbArtworkStore(gameRepository, vndbScraper, _imageDownloads);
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
        _homeContent = new HomePage(this);
        _libraryContent = new LibraryPage(this);
        _settingsContent = new SettingsPage(this);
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

    public NavigationPage? SelectedPage
    {
        get => _selectedPage;
        set
        {
            // 详情页打开时点当前页也要退出详情，否则同页赋值会被当成无变化。
            if (_selectedPage != value || GameDetails is not null)
                NavigateTo(value);
        }
    }

    public object? CurrentPage { get; private set; }

    [ObservableProperty] public partial string? SearchText { get; set; }

    [ObservableProperty] public partial string? VndbTokenInput { get; set; }
    [ObservableProperty] public partial string? VndbTokenNotice { get; set; }

    public int[] DownloadConcurrencyOptions { get; } =
        [.. Enumerable.Range(DownloadSlots.Minimum, DownloadSlots.Maximum - DownloadSlots.Minimum + 1)];
    [ObservableProperty] public partial int ImageDownloadConcurrencyInput { get; set; } = AppSettings.DefaultImageDownloadConcurrency;
    [ObservableProperty] public partial string? DownloadSettingsNotice { get; set; }
    internal int ImageDownloadConcurrency => _imageDownloads.Limit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGames), nameof(CanBrowseGames), nameof(EmptyTitle), nameof(EmptyDescription))]
    public partial IReadOnlyList<GameCard> LibraryGames { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisplayedGames))]
    public partial ObservableCollection<GameCard> DisplayedGames { get; private set; } = [];

    [ObservableProperty] public partial GameCard? SelectedLibraryGame { get; set; }

    partial void OnSelectedLibraryGameChanged(GameCard? value) => QueueDetailArtworkPrefetch(value);

    public GameDetailsViewModel? GameDetails => CurrentPage as GameDetailsViewModel;

    internal async Task OpenGameDetailsAsync(GameCard card, Func<GameCard, Task> edit, Func<GameCard, Task> search)
    {
        if (_shutdown.IsCancellationRequested || GameDetails?.Card.Game.Id == card.Game.Id)
            return;

        _detailsNavigation?.Cancel();
        var details = new GameDetailsViewModel(this, card, edit, search, returnToHome: IsHome);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown);
        _detailsNavigation = request;
        try
        {
            await details.LoadBackdropAsync(card, request.Token);
            if (request.IsCancellationRequested)
                return;

            NavigateTo(details.ReturnToHome ? _library : SelectedPage, details, request);
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!request.IsCancellationRequested)
                await details.RefreshTextAsync(card, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_detailsNavigation, request))
                _detailsNavigation = null;
            if (!ReferenceEquals(GameDetails, details))
                details.ReleaseBackdrop();
        }
    }

    [RelayCommand]
    private void BackFromGameDetails()
    {
        NavigateTo(GameDetails is { ReturnToHome: true } ? _home : SelectedPage);
    }

    private void NavigateTo(NavigationPage? page, GameDetailsViewModel? details = null, CancellationTokenSource? detailsRequest = null)
    {
        if (!ReferenceEquals(_detailsNavigation, detailsRequest))
            _detailsNavigation?.Cancel();
        bool selectionChanged = _selectedPage != page;
        var previousDetails = GameDetails;
        bool wasHomeShowcase = IsHomeShowcase;
        object? content = details is not null ? details : page switch
        {
            null => null,
            _ when page == _home => _homeContent,
            _ when page == _library => _libraryContent,
            _ when page == _settingsPage => _settingsContent,
            _ => new NavigationPageContent(this, page)
        };
        if (Equals(CurrentPage, content) && !selectionChanged)
            return;

        _selectedPage = page;
        CurrentPage = content;
        if (selectionChanged)
        {
            OnPropertyChanged(nameof(SelectedPage));
            OnPropertyChanged(nameof(IsSettings));
            OnPropertyChanged(nameof(IsHome));
            OnPropertyChanged(nameof(SelectedNavigation));
            QueueHomeArtworkLoad();
        }

        if (!ReferenceEquals(previousDetails, details))
            OnPropertyChanged(nameof(GameDetails));
        if (wasHomeShowcase != IsHomeShowcase)
            OnPropertyChanged(nameof(IsHomeShowcase));
        OnPropertyChanged(nameof(CurrentPage));
        previousDetails?.ReleaseBackdrop();
    }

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
        nameof(FeaturedRating), nameof(HasFeaturedPlaytime), nameof(HasFeaturedRating), nameof(HomeArtworkPath),
        nameof(HomeOpeningVideoPath), nameof(HomeVideoPath), nameof(HasHomeVideo), nameof(ShowsHomeVideo))]
    [NotifyCanExecuteChangedFor(nameof(LaunchGameCommand))]
    public partial GameCard? SelectedGame { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHomeVideo), nameof(ShowsHomeVideo), nameof(HomeArtworkPath))]
    public partial string? HomeMediaPath { get; set; }

    internal bool IsHomeVideoMuted { get; set; } = true;

    [ObservableProperty] public partial string Status { get; set; } = "Initializing Local storage";
    [ObservableProperty] public partial string? FeaturedDescription { get; private set; }
    [ObservableProperty] public partial ThemeOption? SelectedTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseTheme), nameof(HomeOpeningVideoPath), nameof(HomeVideoPath),
        nameof(HasHomeVideo), nameof(ShowsHomeVideo), nameof(HomeArtworkPath))]
    public partial bool IsReady { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseTheme))]
    public partial bool IsSavingTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotificationCenterEmpty), nameof(ShowsActivityRing))]
    public partial bool IsBackgroundActivityRunning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotificationCenterEmpty))]
    public partial bool HasNotifications { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadNotifications), nameof(ShowsWarningBadge), nameof(ShowsInformationBadge),
        nameof(ShowsActivityRing), nameof(BackgroundStatusLabel))]
    public partial NotificationSeverity? HighestUnreadNotificationSeverity { get; private set; }

    public bool HasUnreadNotifications => HighestUnreadNotificationSeverity is not null;
    public bool ShowsInformationBadge => HighestUnreadNotificationSeverity == NotificationSeverity.Information;
    public bool ShowsWarningBadge => HighestUnreadNotificationSeverity == NotificationSeverity.Warning;
    public bool ShowsActivityRing => !HasUnreadNotifications || IsBackgroundActivityRunning;
    public bool IsNotificationCenterEmpty => !HasNotifications && !IsBackgroundActivityRunning;
    public string BackgroundStatusLabel => HighestUnreadNotificationSeverity switch
    {
        NotificationSeverity.Error => "Notify · 有错误",
        NotificationSeverity.Warning => "Notify · 有警告",
        NotificationSeverity.Information => "Notify · 有消息",
        _ => "Notify"
    };

    [ObservableProperty] public partial ThemeVariant Theme { get; set; } = ThemeVariant.Default;
    [ObservableProperty] public partial bool GpuAccelerationEnabled { get; private set; } = true;

    public bool IsSettings => SelectedPage == _settingsPage;
    public bool IsHome => SelectedPage == _home;
    public bool IsHomeShowcase => CurrentPage is HomePage;
    public bool HasGames => LibraryGames.Count > 0;
    public bool HasDisplayedGames => DisplayedGames.Count > 0;
    public bool CanBrowseGames => LibraryGames.Count > 1;
    public bool HasFeaturedGame => SelectedGame is not null;
    public string[] FeaturedTags => SelectedGame?.Tags ?? [];
    public string? FeaturedPlaytime => SelectedGame?.Playtime;
    public string? FeaturedRating => SelectedGame?.Rating;
    public bool HasFeaturedPlaytime => FeaturedPlaytime is not null;
    public bool HasFeaturedRating => FeaturedRating is not null;

    private CancellationTokenSource? _featuredLoad;
    private CancellationTokenSource? _homeArtworkLoad;
    private CancellationTokenSource? _backdropPrefetch;
    private string? _prefetchedBackdropGameId;
    private ArtworkCache.Lease? _prefetchedBanner;
    private Bitmap? _prefetchedBackdrop;

    partial void OnSelectedGameChanged(GameCard? value)
    {
        ShowHomeBanner = false;
        _featuredVndbArtwork = IsHomeShowcase ? value?.VndbHomeArtwork?.Path : null;
        _featuredOpeningVideo = value is null ? null : _gameRepository.FindOpeningVideo(value.Game.Id);
        FeaturedDescription = null;
        QueueHomeArtworkLoad();
        QueueDetailArtworkPrefetch(value);

        var previous = _featuredLoad;
        _featuredLoad = null;
        previous?.Cancel();

        if (value is null)
            return;

        var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown);
        _featuredLoad = request;
        _ = StartFeaturedLoadAsync(value, request);
    }

    // Read the description only for a selection that survives rapid cover switching.
    private async Task StartFeaturedLoadAsync(GameCard card, CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(100, request.Token);
            if (request.IsCancellationRequested || SelectedGame != card)
                return;

            _ = LoadFeaturedDescriptionAsync(card);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_featuredLoad, request))
                _featuredLoad = null;
            request.Dispose();
        }
    }

    private void QueueHomeArtworkLoad()
    {
        var previous = _homeArtworkLoad;
        _homeArtworkLoad = null;
        previous?.Cancel();

        if (!IsHomeShowcase || SelectedGame is not { Game.VndbId: { } vndbId } card)
            return;

        PresentHomeArtwork();
        if (card.VndbHomeArtwork?.IsComplete == true)
            return;

        var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown);
        _homeArtworkLoad = request;
        _ = LoadHomeArtworkAsync(card, vndbId, request);
    }

    // 选中卡片就开始解背景，转场结束前位图已就绪。
    internal void QueueDetailArtworkPrefetch(GameCard? card)
    {
        var previous = _backdropPrefetch;
        _backdropPrefetch = null;
        previous?.Cancel();
        DisposePrefetchedArtwork();

        if (card is null || !IsReady || _shutdown.IsCancellationRequested)
            return;

        var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown);
        _backdropPrefetch = request;
        _ = PrefetchDetailArtworkAsync(card, request);
    }

    private async Task PrefetchDetailArtworkAsync(GameCard card, CancellationTokenSource request)
    {
        try
        {
            var (banner, backdrop) = await GameDetailsViewModel.LoadArtworkAsync(this, card, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_backdropPrefetch, request))
            {
                banner?.Dispose();
                backdrop?.Dispose();
                return;
            }

            _prefetchedBackdropGameId = card.Game.Id;
            _prefetchedBanner = banner;
            _prefetchedBackdrop = backdrop;
        }
        finally
        {
            if (ReferenceEquals(_backdropPrefetch, request))
                _backdropPrefetch = null;
            request.Dispose();
        }
    }

    internal async Task<(ArtworkCache.Lease? Banner, Bitmap? Backdrop)> TakeDetailArtworkAsync(GameCard card,
        CancellationToken token)
    {
        if (_prefetchedBackdropGameId == card.Game.Id)
        {
            var result = (_prefetchedBanner, _prefetchedBackdrop);
            _prefetchedBanner = null;
            _prefetchedBackdrop = null;
            _prefetchedBackdropGameId = null;
            return result;
        }

        // 预取还没结束或不是这张卡：停掉预取，按需加载，避免同一张图解码两次。
        var pending = _backdropPrefetch;
        _backdropPrefetch = null;
        pending?.Cancel();
        return await GameDetailsViewModel.LoadArtworkAsync(this, card, token);
    }

    internal void ReleaseDetailArtwork()
    {
        var pending = _backdropPrefetch;
        _backdropPrefetch = null;
        pending?.Cancel();
        DisposePrefetchedArtwork();
    }

    private void DisposePrefetchedArtwork()
    {
        _prefetchedBanner?.Dispose();
        _prefetchedBanner = null;
        _prefetchedBackdrop?.Dispose();
        _prefetchedBackdrop = null;
        _prefetchedBackdropGameId = null;
    }

    private async Task LoadHomeArtworkAsync(GameCard card, string vndbId, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            if (card.VndbHomeArtwork is null)
            {
                await Task.Delay(100, token);
                token.ThrowIfCancellationRequested();
                if (card.VndbHomeArtwork is null)
                {
                    // 只读本地缓存；缺图时主页用封面兜底，下载交给搜索信息触发。
                    var local = await ReadLocalVndbArtworkAsync(card.Game.Id, vndbId, token);
                    token.ThrowIfCancellationRequested();
                    if (card.VndbHomeArtwork is null)
                        card.ApplyVndbArtwork(local);
                    PresentHomeArtwork();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException
                                          or InvalidOperationException or JsonException or ArgumentException)
        {
            Trace.TraceWarning($"Could not load VNDB home artwork {vndbId}: {error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_homeArtworkLoad, request))
                _homeArtworkLoad = null;
            request.Dispose();
        }
    }

    private void PresentHomeArtwork()
    {
        string? path = SelectedGame?.VndbHomeArtwork?.Path;
        if (!IsHomeShowcase || _featuredVndbArtwork == path)
            return;

        _featuredVndbArtwork = path;
        OnPropertyChanged(nameof(HomeArtworkPath));
    }

    private async Task LoadFeaturedDescriptionAsync(GameCard card)
    {
        try
        {
            string? description = await Task.Run(() => _gameRepository.ReadPresentation(card.Game.Id).HomeDetails
                ?? _gameRepository.ReadDescription(card.Game.Id), _shutdown);
            if (SelectedGame == card && !_shutdown.IsCancellationRequested && !string.IsNullOrWhiteSpace(description))
                FeaturedDescription = description;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Failed to read the home page description: {error.Message}");
        }
    }
    public string? HomeOpeningVideoPath => HomeOpeningVideoEnabled && IsReady && SelectedGame is not null
        ? _featuredOpeningVideo : null;
    public string? HomeVideoPath => HomeOpeningVideoEnabled
        ? HomeOpeningVideoPath ?? (IsHomeVideo(HomeMediaPath) ? HomeMediaPath : null) : null;

    public bool HasHomeVideo => HomeVideoPath is not null;
    // With an OP video the hero is video-only: returning null keeps LocalArtwork from decoding the
    // full-size backdrop at all, instead of loading it and hiding it behind the player.
    public string? HomeArtworkPath => HomeOpeningVideoPath is not null && !ShowHomeBanner
        ? null
        : SelectedGame?.HeroPath ?? _featuredVndbArtwork ?? (IsHomeVideo(HomeMediaPath) ? null : HomeMediaPath)
        ?? (HomeOpeningVideoEnabled ? null : SelectedGame?.CoverPath);
    public bool ShowsHomeVideo => HasHomeVideo && !ShowHomeBanner;
    public bool IsLibraryFiltered => LibraryFilter != LibraryInstallationFilter.All || !ShowNonLocalGames
        || _libraryPlayStatus is not null || _libraryTag is not null || _libraryMinimumRating is not null;
    internal string? LibraryPlayStatus => _libraryPlayStatus;
    internal string? LibraryTag => _libraryTag;
    internal double? LibraryMinimumRating => _libraryMinimumRating;
    public bool IsLibrarySorted => LibrarySort != LibrarySortOrder.Recent;
    public string EmptyTitle => HasGames ? "没有符合条件的游戏" : "还没有入库的游戏";
    public string EmptyDescription => HasGames ? "试试调整搜索或过滤条件。" : "可以添加本地游戏或仅添加记录。";
    public bool CanChooseTheme => IsReady && !IsSavingTheme;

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
        using var activity = BeginBackgroundActivity("Initializing local storage");
        try
        {
            var (settings, games) = await Task.Run(async () =>
            {
                _databases.InitializeLibrary();
                _gameRepository.RecoverLibraryFileWrites();
                try
                {
                    _gameRepository.MigrateLegacyCovers(shutdown);
                    // 老数据只有按目录约定命名的头像缓存，一次性把位置登记进 metadata。
                    _gameRepository.MigrateCharacterPortraitPaths(shutdown);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    Trace.TraceWarning($"Could not migrate legacy covers: {error.Message}");
                }
                // Folders a previous removal could not delete because they were locked.
                _gameRepository.CleanupDeferredRemovals();
                shutdown.ThrowIfCancellationRequested();
                InitializeTelemetry();
                await _config.InitializeAsync(shutdown);
                var preferences = await _config.ReadSettingsAsync(shutdown);
                await _pluginHost.InitializeAsync(shutdown);
                return (preferences, ReadLibraryCards(shutdown));
            }, shutdown);

            _ = CleanupDeletedBackdropsAsync(gameId: null);
            _settings = settings;
            GpuAccelerationEnabled = settings.GpuAccelerationEnabled;
            HomeOpeningVideoEnabled = settings.HomeOpeningVideoEnabled;
            HomeVideoEndBehavior = HomeVideoEndOptions.Any(option => option.Id == settings.HomeVideoEndBehavior)
                ? settings.HomeVideoEndBehavior
                : "loop";
            SelectedHomeVideoEndOption = HomeVideoEndOptions.First(option => option.Id == HomeVideoEndBehavior);
            VideoDecodeMode = VideoDecodeModeOptions.Any(option => option.Id == settings.VideoDecodeMode)
                ? settings.VideoDecodeMode
                : "auto";
            SelectedVideoDecodeMode = VideoDecodeModeOptions.First(option => option.Id == VideoDecodeMode);
            YtDlpConcurrentFragments = Math.Clamp(settings.YtDlpConcurrentFragments, 1, 4);
            SelectedYtDlpConcurrentFragments = YtDlpConcurrentFragments;
            HlsSegmentConcurrency = Math.Clamp(settings.HlsSegmentConcurrency, 1, 8);
            SelectedHlsSegmentConcurrency = HlsSegmentConcurrency;
            ApplyTranslationSettings(settings);
            ApplyDownloadSettings();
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
            Status = "Local storage ready";
            ResumeOpeningVideoDownloads();
#if DEBUG
            Trace.TraceInformation($"Local storage ready, {games.Count} game(s) loaded.");
#endif
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation("Local storage initialization cancelled.");
#endif
        }
        catch (Exception error)
        {
            Status = "Initialize Failed";
            ReportError("Cannot Initial Local Data", error);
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
            Trace.TraceWarning($"Telemetry database unavailable, skipped: {error.Message}");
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
        // 对象和顺序都相同时保留原集合，避免列表重新生成现有项的容器。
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

    private IReadOnlyList<GameCard> ReadLibraryCards(CancellationToken cancellationToken)
    {
        var games = _databases.ReadLibraryGames(cancellationToken);
        var cards = new List<GameCard>(games.Count);
        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cards.Add(new GameCard(game));
        }
        return cards;
    }

    private void ReplaceLibrary(IReadOnlyList<GameCard> games, string? librarySelectionId = null)
    {
        // 刷新会创建新的卡片对象。主页与游戏库各自按游戏 ID 恢复选择，游戏库只在筛选结果中恢复。
        var homeSelectionId = SelectedGame?.Game.Id;
        librarySelectionId ??= SelectedLibraryGame?.Game.Id;
        LibraryGames = games;
        SelectedGame = LibraryGames.FirstOrDefault(card => card.Game.Id == homeSelectionId) ?? LibraryGames.FirstOrDefault();
        ApplySearch();
        SelectedLibraryGame = DisplayedGames.FirstOrDefault(card => card.Game.Id == librarySelectionId);
        if (GameDetails is not { } details)
            return;

        var card = LibraryGames.FirstOrDefault(item => item.Game.Id == details.Card.Game.Id);
        if (card is null)
            BackFromGameDetails();
        else
            _ = details.RefreshAsync(card, _shutdown);
    }

    internal Task<(GameDraft Original, GameDraft Form, GamePresentation OriginalPresentation, GamePresentation Presentation, ScraperGameIds ScraperIds)>
        ReadGameForEditAsync(LibraryGame game) =>
        RunLibraryIoAsync("读取游戏信息", () =>
        {
            string id = game.Id;
            var original = _gameRepository.ReadForEdit(id);
            var form = original with
            {
                CoverPath = _databases.ResolveArtworkPath(original.CoverPath),
                BannerPath = _databases.ResolveArtworkPath(original.BannerPath)
            };
            var stored = _gameRepository.ReadPresentation(id);
            var (description, details) = _gameRepository.ReadScrapedDetails(id);
            var presentation = ResolveDetailBackdrops(stored) with
            {
                Description = description,
                OpeningVideoPath = _gameRepository.FindOpeningVideo(id),
                Characters = details?.Characters ?? []
            };
            var scraperIds = ScraperGameIds.From(null, null, details)
                .WithFallback(ScraperGameIds.From(game.ExternalSource, game.ExternalId, null))
                .WithFallback(new ScraperGameIds(VndbId: game.VndbId));
            return (original, form, stored, presentation, scraperIds);
        });

    internal Task<GamePresentation> ReadEditedBackdropsAsync(string id, CancellationToken token) =>
        Task.Run(() => ResolveDetailBackdrops(_gameRepository.ReadPresentation(id)), token);

    private GamePresentation ResolveDetailBackdrops(GamePresentation presentation) => presentation with
    {
        BackdropPath = _gameRepository.ResolvePresentationPath(presentation.BackdropPath),
        AdditionalBackdropPaths = presentation.AdditionalBackdropPaths?
            .Select(_gameRepository.ResolvePresentationPath).OfType<string>().ToArray()
    };

    internal Task<LocalGameScan> ScanGamesAsync(string root, CancellationTokenSource cancellation)
    {
        var paths = LibraryGames.Select(card => card.Game.ExecutablePath).OfType<string>().ToArray();
        return RunBackgroundAsync("Scanning local game folders", async token =>
        {
            var scan = await Task.Run(() => LocalGameScanner.Scan(root, paths, token), token);
#if DEBUG
            Trace.TraceInformation($"Scan found {scan.Candidates.Count} launch file(s).");
            if (scan.UnreadableDirectories > 0)
                Trace.TraceWarning($"Scan skipped {scan.UnreadableDirectories} unreadable directory(ies).");
#endif
            return scan;
        }, cancellation);
    }

    internal async Task<IReadOnlyList<string>> ImportScannedGamesAsync(IReadOnlyList<ScannedGameImport> games,
        IReadOnlyDictionary<string, OpeningVideoChoice>? openingVideos = null)
    {
        var imported = await RunLibraryIoAsync("写入批量扫描结果", () => _gameRepository.ImportScannedGamesWithExecutables(games));
        foreach (var game in imported)
            StartSavedArtworkDownloads(game.Id, game.VndbId, game.Title);

        if (HomeOpeningVideoEnabled && openingVideos is { Count: > 0 })
            QueueBatchOpeningVideos(imported, openingVideos);
        return [.. imported.Select(game => game.Id)];
    }

    internal Task<(string? Description, ScrapedGameDetails? Details)> ReadScrapedDetailsAsync(
        string id, CancellationTokenSource? request = null) =>
        RunBackgroundAsync("读取游戏资料", token => Task.Run(() => _gameRepository.ReadScrapedDetails(id), token), request);

    internal async Task<string> AddGameAsync(GameDraft game, ScrapedGame? metadata, byte[]? cover, string? openingVideo = null)
    {
        if (metadata is not null)
            metadata = await AttachSteamAppIdAsync(metadata);
        string id = await RunLibraryIoAsync("添加游戏",
            () => metadata is null ? _gameRepository.Add(game)
                : _gameRepository.AddScrapedGame(game, metadata, cover, openingVideo));
        if (metadata is not null)
            StartSavedArtworkDownloads(id, metadata.VndbId, game.Title.Trim());
        return id;
    }

    internal async Task ApplyScrapedMetadataAsync(string id, ScrapedGame metadata, byte[]? cover, string? openingVideo = null)
    {
        metadata = await AttachSteamAppIdAsync(metadata);
        string title = await RunLibraryIoAsync("更新刮削资料",
            () => _gameRepository.ApplyScrapedMetadata(id, metadata, cover, openingVideo));
        StartSavedArtworkDownloads(id, metadata.VndbId, title);
    }

    // VNDB 把 Steam 链接放在 release 行，VN 级 extlinks 常常是空的，保存前补查一次。
    private async Task<ScrapedGame> AttachSteamAppIdAsync(ScrapedGame metadata)
    {
        if (metadata.Details?.SteamAppId is not null || metadata.VndbId is not { } vndbId)
            return metadata;
        try
        {
            return await _vndbScraper.FindSteamAppIdAsync(vndbId, _shutdown) is { } appId
                ? metadata with { Details = (metadata.Details ?? new ScrapedGameDetails()) with { SteamAppId = appId } }
                : metadata;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException
                                          or ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            Trace.TraceWarning($"无法补查 Steam AppID：{error.Message}");
            return metadata;
        }
    }

    private void StartSavedArtworkDownloads(string id, string? vndbId, string title)
    {
        if (vndbId is not null && !_vndbArtworkRequests.ContainsKey((id, vndbId))
            && !_artworkRetryLoops.Contains((id, vndbId)))
            _ = EnsureVndbArtworkAsync(id, vndbId, title, notifyFailure: true);
        else
            _ = PrefetchCharacterPortraitsAsync(id, title);
    }

    // One notification row per game: VNDB artwork and character portraits share it.
    private readonly Dictionary<string, GameImageActivity> _imageActivityRows = [];

    internal GameImageActivity BeginGameImageActivity(string gameId, string title)
    {
        lock (_imageActivityRows)
        {
            if (_imageActivityRows.TryGetValue(gameId, out var running))
            {
                running.AddReference();
                return running;
            }

            var activity = new GameImageActivity(this, _imageDownloads, gameId, title, _shutdown);
            _imageActivityRows[gameId] = activity;
            return activity;
        }
    }

    internal void EndImageActivityRow(GameImageActivity activity)
    {
        lock (_imageActivityRows)
        {
            if (_imageActivityRows.TryGetValue(activity.GameId, out var current) && ReferenceEquals(current, activity))
                _imageActivityRows.Remove(activity.GameId);
        }
    }

    internal bool HasOpeningVideo(string id) => _gameRepository.FindOpeningVideo(id) is not null;

    internal async Task<string> SaveSelectedGameAsync(string title, ScraperSearchRow? row, string? targetGameId,
        string? executablePath, byte[]? previewCover, CancellationTokenSource request, string? openingVideo = null)
    {
        using var update = targetGameId is { } gameId ? TryBeginGameDownload(gameId, request.Token) : null;
        if (targetGameId is not null && update is null)
            request.Cancel();
        request.Token.ThrowIfCancellationRequested();
        using var stopUpdate = update?.Token.Register(() =>
        {
            if (!request.IsCancellationRequested)
                request.Cancel();
        }) ?? default;

        var selected = row?.PreviewedCover;
        var metadata = row is null ? null : row.LoadedDetails ?? await ReadScraperDetailsAsync(row, request);
        // 入库一律写清洗后的简介；有译文时用译文覆盖。
        if (metadata is not null)
            metadata = metadata with
            {
                Description = DescriptionText.Clean(
                    row is { HasTranslatedDescription: true } ? row.Metadata.Description : metadata.Description)
            };
        byte[]? cover = null;
        if (row is not null && metadata is not null)
            cover = await ReadCoverForImportAsync(row.Scraper, metadata, request) ?? previewCover;

        request.Token.ThrowIfCancellationRequested();
        bool coverUnavailable = cover is null && metadata is not null
            && (selected is not null || ScraperCover.HasAddress(metadata));
        if (targetGameId is { } target && metadata is not null)
        {
            await ApplyScrapedMetadataAsync(target, metadata, cover, openingVideo);
            request.Token.ThrowIfCancellationRequested();
            if (coverUnavailable)
                Notify("游戏信息已更新，封面暂不可用。", NotificationSeverity.Warning);
            else if (openingVideo is null)
                Notify("游戏信息已更新。", NotificationSeverity.Information);
            return target;
        }

        var draft = GameDraft.ForImport(title, metadata,
            executablePath is null ? null : Path.GetDirectoryName(executablePath), executablePath);
        string id = await AddGameAsync(draft, metadata, cover, openingVideo);
        if (coverUnavailable)
            Notify("游戏已添加，封面暂不可用。", NotificationSeverity.Warning);
        return id;
    }

    internal async Task<(IReadOnlyList<IMetadataScraper> Sources, string? Warning)> ReadScraperSourcesAsync()
    {
        using var activity = BeginBackgroundActivity("Reading scraper configuration");
        try
        {
            var sources = await _scrapers.GetSourcesAsync(_shutdown);
#if DEBUG
            Trace.TraceInformation($"Loaded {sources.Count} scraper(s).");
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
        RunBackgroundAsync($"Searching game info · {scraper.Name} · {title}", async token =>
        {
            var result = await scraper.SearchAsync(title, token);
#if DEBUG
            Trace.TraceInformation($"{scraper.Name} search for \"{title}\" returned {result.Games.Count} result(s).");
#endif
            return result;
        }, cancellation, showActivity);

    internal Task<ScrapedGame> ReadScraperDetailsAsync(ScraperSearchRow row, CancellationTokenSource cancellation,
        bool showActivity = true) =>
        row.Scraper is IMetadataScraperWithDetails scraper
            ? RunBackgroundAsync($"Reading game info · {scraper.Name} · {row.Title}",
                token => scraper.ReadDetailsAsync(row.Game, token), cancellation, showActivity)
            : Task.FromResult(row.Game);

    internal Task<byte[]> DownloadScraperImageAsync(IMetadataScraper scraper, Uri address, bool original,
        CancellationTokenSource cancellation, bool showActivity = true) =>
        RunBackgroundAsync($"Downloading image · {scraper.Name}",
            token => _imageDownloads.RunAsync(() => scraper.DownloadImageAsync(address, original, token), token),
            cancellation, showActivity, notifyErrors: false);

    internal async Task<(byte[] Bytes, Bitmap Preview, ScraperCoverSource Source)?> LoadScraperCoverAsync(IMetadataScraper scraper,
        ScrapedGame game, int width, CancellationTokenSource cancellation, bool showActivity = true,
        Action<Uri, string, Exception>? failed = null, ScraperCoverSource? selected = null, bool preferOriginal = false)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown, cancellation.Token);
        using var activity = showActivity ? BeginBackgroundActivity($"Downloading cover · {scraper.Name} · {game.Title}",
            cancellation: cancellation) : null;
        return await _imageDownloads.RunAsync(
            () => ScraperCover.LoadAsync(scraper, game, width, request.Token, failed, selected, preferOriginal), request.Token);
    }

    internal async Task<byte[]?> ReadCoverForImportAsync(IMetadataScraper scraper, ScrapedGame game, CancellationTokenSource cancellation,
        bool showActivity = true)
    {
        if (!ScraperCover.HasAddress(game))
            return null;

        // The library shows this file, so the original wins over the thumbnail the dialog previewed.
        var cover = await LoadScraperCoverAsync(scraper, game, 300, cancellation, showActivity,
            (address, stage, error) => Trace.TraceWarning($"{scraper.Name} · {game.Id} 封面{stage}失败（{address.IdnHost}）。{error.Message}"),
            preferOriginal: true);
        if (cover is not { } result)
            return null;
        result.Preview.Dispose();
        return result.Bytes;
    }

    internal Task<VndbArtworkGallery> GetVndbGalleryAsync(ScrapedGame game, CancellationTokenSource cancellation) =>
        RunBackgroundAsync($"Reading VNDB gallery · {game.Title}",
            token => _vndbScraper.GetGalleryAsync(game with { Id = game.VndbId! }, token), cancellation, notifyErrors: false);

    internal Task<LocalVndbArtwork> ReadLocalVndbArtworkAsync(string id, string vndbId, CancellationToken token) =>
        Task.Run(() => _vndbArtwork.GetLocal(id, vndbId, token), token);

    internal async Task<LocalVndbArtwork> ReadVndbArtworkAsync(string id, string vndbId, string title)
    {
        var key = (id, vndbId);
        if (_vndbArtworkRequests.TryGetValue(key, out var existing))
            return await existing;

        using var operation = TryBeginGameDownload(id);
        if (operation is null)
            return new LocalVndbArtwork([], null);

        _ = PrefetchCharacterPortraitsAsync(id, title);
        var download = LoadVndbArtworkAsync(id, vndbId, title, operation.Token);
        _vndbArtworkRequests.Add(key, download);
        try
        {
            return await download;
        }
        finally
        {
            _vndbArtworkRequests.Remove(key);
        }
    }

    private async Task<LocalVndbArtwork> LoadVndbArtworkAsync(string id, string vndbId, string title, CancellationToken token)
    {
        using var activity = BeginGameImageActivity(id, title);
        try
        {
            await activity.Admitted.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            using var lane = ImageDownloadScope.Enter();
            var artwork = await _vndbArtwork.GetAsync(id, vndbId, token, activity.ReportImage, activity.AddTotal);
            token.ThrowIfCancellationRequested();
            LibraryGames.FirstOrDefault(card => card.Game.Id == id && card.Game.VndbId == vndbId)
                ?.ApplyVndbArtwork(artwork);
            PresentHomeArtwork();
            return artwork;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new LocalVndbArtwork([], null);
        }
    }

    private readonly HashSet<(string Id, string VndbId)> _artworkRetryLoops = [];

    private async Task EnsureVndbArtworkAsync(string id, string vndbId, string title, bool notifyFailure = false,
        bool retryNow = false)
    {
        using var operation = TryBeginGameDownload(id);
        var key = (id, vndbId);
        if (operation is null || notifyFailure && !_artworkRetryLoops.Add(key))
            return;

        var token = operation.Token;
        try
        {
            int attempts = notifyFailure ? ArtworkRetryAttempts : 1;
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (retryNow)
                    _vndbArtwork.ClearCooldown(id, vndbId);

                var artwork = await ReadVndbArtworkAsync(id, vndbId, title);
                token.ThrowIfCancellationRequested();
                if (artwork.IsComplete)
                {
                    ClearDownloadRetries(id, RetryArtworkLabel);
                    return;
                }
                if (!notifyFailure)
                    return;

                if (attempt == attempts)
                {
                    NotifyDownloadFailure(id, RetryArtworkLabel, $"{title} · VNDB 图片下载失败，已尝试 {attempts} 次。",
                        NotificationSeverity.Warning, RetryAsync);
                    return;
                }

                retryNow = await WaitForArtworkRetryAsync(id, vndbId, title, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Trace.TraceWarning($"Could not download VNDB artwork {vndbId}: {error.Message}");
            if (notifyFailure && !token.IsCancellationRequested)
                NotifyDownloadFailure(id, RetryArtworkLabel, $"{title} · VNDB 图片下载失败：{error.Message}",
                    NotificationSeverity.Warning, RetryAsync);
        }
        finally
        {
            if (notifyFailure)
                _artworkRetryLoops.Remove(key);
        }

        return;

        Task RetryAsync() => EnsureVndbArtworkAsync(id, vndbId, title, notifyFailure: true, retryNow: true);
    }

    private async Task<bool> WaitForArtworkRetryAsync(string id, string vndbId, string title, CancellationToken token)
    {
        var remaining = _vndbArtwork.GetCooldownRemaining(id, vndbId);
        var delay = remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(5);
        var retryRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        NotifyDownloadFailure(id, RetryArtworkLabel, $"{title} · VNDB 图片下载失败，{Math.Ceiling(delay.TotalSeconds)} 秒后自动重试。",
            NotificationSeverity.Warning, () =>
            {
                retryRequested.TrySetResult();
                return Task.CompletedTask;
            });
        try
        {
            await retryRequested.Task.WaitAsync(delay, token);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            ClearDownloadRetries(id, RetryArtworkLabel);
        }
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
        using (BeginBackgroundActivity("Downloading VNDB play state", cancellation: request))
        {
            try
            {
                state = await _vndbScraper.ReadPlayStateAsync(vndbId, _settings.VndbToken, request.Token);
                request.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
#if DEBUG
                Trace.TraceInformation("Cancelled: downloading VNDB play state");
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
            Trace.TraceInformation($"VNDB {vndbId} has no play state or personal rating to download.");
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

    internal async Task UpdateGameAsync(string id, GameDraft original, GameDraft form, GameDraft game,
        GamePresentation originalPresentation, GamePresentation presentation, ScraperGameIds scraperIds,
        IReadOnlyCollection<string> removedVndbBackdrops)
    {
        await RunLibraryIoAsync("保存游戏信息", () => _gameRepository.Update(id, original, game with
        {
            CoverPath = (game.CoverPath ?? "") == (form.CoverPath ?? "") ? original.CoverPath : game.CoverPath,
            BannerPath = (game.BannerPath ?? "") == (form.BannerPath ?? "") ? original.BannerPath : game.BannerPath
        }, originalPresentation, presentation, scraperIds, removedVndbBackdrops));
        _ = CleanupDeletedBackdropsAsync(id);
    }

    private async Task CleanupDeletedBackdropsAsync(string? gameId)
    {
        int[] retryDelays = [0, 150, 400, 2_000, 10_000, 30_000];
        foreach (int delay in retryDelays)
        {
            try
            {
                if (delay != 0)
                    await Task.Delay(delay, _shutdown);
                if (await Task.Run(() => _gameRepository.CleanupDeferredBackdrops(gameId), _shutdown))
                    return;
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                Trace.TraceWarning($"暂时无法清理详情页背景。{error.Message}");
            }
        }
    }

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

    // Lets the home view release the video file it is playing before the game directory is cleaned up.
    internal event Func<Task>? HomePlaybackStopRequested;

    internal async Task RemoveGamesAsync(IReadOnlyList<string> ids)
    {
        var targets = ids.Where(_removingGameIds.Add).ToArray();
        if (targets.Length == 0)
            return;

        try
        {
            string title = $"正在删除 {targets.Length} 款游戏";
            using var activity = BeginBackgroundActivity(title, isInformation: true);
            await StopGameDownloadsAsync(targets);

            // A playing OP can keep its file open on Windows while the repository tries to delete it.
            if (HomePlaybackStopRequested is { } stopPlayback)
                await stopPlayback();

            var deferred = await RunBackgroundAsync(title,
                token => Task.Run(() => _gameRepository.RemoveMany(targets), token), showActivity: false);
            foreach (string id in targets)
                ClearDownloadRetries(id);
            if (deferred.Count > 0)
            {
                Notify($"{DescribeRemovedGames(targets)}已从库中移除，有 {deferred.Count} 个数据文件夹将于下次启动时重试清理。",
                    NotificationSeverity.Warning);
            }
        }
        finally
        {
            try
            {
                await RefreshLibraryAsync();
            }
            finally
            {
                _removingGameIds.ExceptWith(targets);
            }
        }
    }

    // The library refresh happens after this returns, so the titles are still available here.
    private string DescribeRemovedGames(IReadOnlyList<string> ids)
    {
        string[] titles =
        [
            .. ids
                .Select(id => LibraryGames.FirstOrDefault(card => card.Game.Id == id)?.Title)
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .OfType<string>()
        ];

        return titles.Length switch
        {
            0 => "游戏",
            1 => $"「{titles[0]}」",
            _ => $"「{titles[0]}」等 {titles.Length} 项"
        };
    }

    private Task<T> RunLibraryIoAsync<T>(string title, Func<T> operation) =>
        RunBackgroundAsync(title, token => Task.Run(operation, token));

    private Task RunLibraryIoAsync(string title, Action operation) => RunLibraryIoAsync(title, () =>
    {
        operation();
        return true;
    });

    internal async Task<SteamStoreClient.SteamTrailer?> FindSteamOpeningVideoAsync(ScrapedGame metadata, CancellationToken token)
    {
        string? appId = metadata.Details?.SteamAppId;
        if (string.IsNullOrEmpty(appId) && metadata.VndbId is { } vndbId)
        {
            if (!await _vndbScraper.HasSteamReleaseAsync(vndbId, token))
                return null;
            appId = await _vndbScraper.FindSteamAppIdAsync(vndbId, token);
        }

        appId ??= await _steamStore.FindAppIdAsync(metadata.Title, token);
        return string.IsNullOrEmpty(appId) ? null : await _steamStore.ReadOpeningMovieAsync(appId, token);
    }

    private async Task<T> RunBackgroundAsync<T>(string title, Func<CancellationToken, Task<T>> operation,
        CancellationTokenSource? cancellation = null, bool showActivity = true, bool notifyErrors = true)
    {
        using var request = cancellation is null ? null : CancellationTokenSource.CreateLinkedTokenSource(_shutdown, cancellation.Token);
        var token = request?.Token ?? _shutdown;
        using var activity = showActivity ? BeginBackgroundActivity(title, cancellation: cancellation) : null;
#if DEBUG
        if (!showActivity)
            Trace.TraceInformation($"Started: {title}");
#endif
        try
        {
            var result = await operation(token);
            request?.Token.ThrowIfCancellationRequested();
#if DEBUG
            Trace.TraceInformation($"Finished: {title}");
#endif
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation($"Cancelled: {title}");
#endif
            throw;
        }
        catch (Exception error)
        {
#if DEBUG
            if (notifyErrors)
                Trace.TraceError($"Failed: {title}{Environment.NewLine}{error}");
            else
                Trace.TraceWarning($"Failed: {title}{Environment.NewLine}{error}");
#endif
            if (notifyErrors)
                AddNotification(error.Message, NotificationSeverity.Error);
            throw;
        }
    }

    internal BackgroundActivity BeginBackgroundActivity(string title, int? total = null,
        CancellationTokenSource? cancellation = null, bool isInformation = false)
    {
#if DEBUG
        Trace.TraceInformation($"Started: {title}");
#endif
        var activity = new BackgroundActivity(this, title, total, cancellation, isInformation);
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
            var games = await RunLibraryIoAsync("刷新游戏库", () => ReadLibraryCards(_shutdown));
            if (revealAddedGame)
            {
                SearchText = null;
                LibraryFilter = LibraryInstallationFilter.All;
                SetLibraryDetailsFilter(null, null, null);
                if (games.Any(card => card.Game.Id == selectedId && card.IsNonLocal))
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

    internal void MoveFeaturedGame(int step)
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
    private void OpenLibrary() => NavigateTo(_library);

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
        Trace.TraceInformation($"Launching game: {game.Title} · {game.Id}");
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
            bool useShellExecute = LocalGameExecutable.IsAppBundle(executable);
            var process = Process.Start(new ProcessStartInfo(executable, game.LaunchArguments ?? "")
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = useShellExecute
            });
            if (useShellExecute)
                process?.Dispose();
            else if (process is not null)
                _ = RecordGamePlaytimeAsync(game.Id, process);
#if DEBUG
            Trace.TraceInformation($"Launch request sent: {game.Title} · {game.Id}");
#endif
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (LocalGameExecutable.CurrentStatus(game.InstallDirectory, executable) == "missing_path")
                await RefreshLibraryAsync();
            ReportError("无法启动游戏", error);
        }
    }

    private async Task RecordGamePlaytimeAsync(string gameId, Process process)
    {
        // shortcut: 只记录启动器直接启动且已退出的进程。需要跨应用退出或追踪子进程时再扩展。
        using (process)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                await process.WaitForExitAsync(_shutdown);
                long seconds = Stopwatch.GetElapsedTime(started).Ticks / TimeSpan.TicksPerSecond;
                if (seconds == 0)
                    return;

                await RunLibraryViewUpdateAsync(async () =>
                {
                    long? total = await Task.Run(() => _gameRepository.AddPlaytime(gameId, seconds), _shutdown);
                    if (total is not { } playtime || LibraryGames.FirstOrDefault(item => item.Game.Id == gameId) is not { } card)
                        return;

                    card.ApplyPlaytime(playtime);
                    if (SelectedGame == card)
                    {
                        OnPropertyChanged(nameof(FeaturedPlaytime));
                        OnPropertyChanged(nameof(HasFeaturedPlaytime));
                    }
                });
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                ReportError("无法记录游玩时长", error);
            }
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
        using var activity = BeginBackgroundActivity("Saving theme settings");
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
    private async Task ToggleGpuAccelerationAsync()
    {
        bool enabled = !GpuAccelerationEnabled;
        if (await TrySaveSettingsAsync(settings => settings with { GpuAccelerationEnabled = enabled },
                "无法保存 GPU 加速设置", () => OnPropertyChanged(nameof(GpuAccelerationEnabled))))
            GpuAccelerationEnabled = enabled;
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

        if (await TrySaveSettingsAsync(settings => settings with { VndbToken = string.IsNullOrEmpty(token) ? null : token },
                "无法保存 VNDB Token"))
            VndbTokenNotice = string.IsNullOrEmpty(token) ? "VNDB Token 已移除。" : "VNDB Token 已保存。";
    }

    private void ApplyDownloadSettings()
    {
        _imageDownloads.SetLimit(_settings.ImageDownloadConcurrency);
        _videoDownloads.SetLimit(Math.Clamp(_settings.VideoDownloadConcurrency, 1, MaximumVideoDownloadConcurrency));
        ImageDownloadConcurrencyInput = _imageDownloads.Limit;
        VideoDownloadConcurrencyInput = _videoDownloads.Limit;
    }

    [RelayCommand]
    private async Task SaveDownloadSettingsAsync()
    {
        DownloadSettingsNotice = null;
        int images = Math.Clamp(ImageDownloadConcurrencyInput, DownloadSlots.Minimum, DownloadSlots.Maximum);
        int videos = Math.Clamp(VideoDownloadConcurrencyInput, 1, MaximumVideoDownloadConcurrency);
        if (!await TrySaveSettingsAsync(settings => settings with
            {
                ImageDownloadConcurrency = images,
                // Character art shares the same queue now; keep the legacy field in sync so an old
                // config file cannot disagree with the single limit shown in settings.
                PortraitDownloadConcurrency = images,
                VideoDownloadConcurrency = videos
            }, "无法保存下载设置"))
            return;

        ApplyDownloadSettings();
        DownloadSettingsNotice = "下载设置已保存。";
    }

    [RelayCommand]
    private async Task ResetDownloadSettingsAsync()
    {
        ImageDownloadConcurrencyInput = AppSettings.DefaultImageDownloadConcurrency;
        VideoDownloadConcurrencyInput = AppSettings.DefaultVideoDownloadConcurrency;
        await SaveDownloadSettingsAsync();
        DownloadSettingsNotice = "已恢复默认下载设置。";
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
            Trace.TraceInformation("Settings saved.");
#endif
        }
        finally
        {
            _settingsWrite.Release();
        }
    }

    // Settings the user edits from the UI share one failure policy: roll the control back, report the
    // error, and stay quiet when the write was cancelled by shutdown.
    private async Task<bool> TrySaveSettingsAsync(Func<AppSettings, AppSettings> update, string errorMessage,
        Action? rollback = null)
    {
        try
        {
            await SaveSettingsAsync(update);
            return true;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            rollback?.Invoke();
            ReportError(errorMessage, error);
            return false;
        }
    }

    internal static bool IsHomeVideo(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is
        ".mp4" or ".m4v" or ".webm" or ".mkv" or ".mov" or ".avi";

    internal async Task SetPluginEnabledAsync(PluginOption option, bool enabled)
    {
        using var activity = BeginBackgroundActivity("Updating plugin state");
        try
        {
            await Task.Run(() => _pluginHost.SetEnabledAsync(option.Info.Id, enabled, _shutdown), _shutdown);
#if DEBUG
            Trace.TraceInformation(enabled ? $"Plugin {option.Info.Id} enabled." : $"Plugin {option.Info.Id} disabled.");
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

    internal void Notify(string message, NotificationSeverity severity = NotificationSeverity.Error,
        NotificationRetry? retry = null)
    {
#if DEBUG
        if (severity == NotificationSeverity.Information)
            Trace.TraceInformation(message);
        else if (severity == NotificationSeverity.Warning)
            Trace.TraceWarning(message);
        else
            Trace.TraceError(message);
#endif
        AddNotification(message, severity, retry);
    }

    private void NotifyDownloadFailure(string id, string retryLabel, string message, NotificationSeverity severity,
        Func<Task> retry)
    {
        ClearDownloadRetries(id, retryLabel);
        AsyncRelayCommand? command = null;
        command = new AsyncRelayCommand(() =>
        {
            if (_shutdown.IsCancellationRequested || _removingGameIds.Contains(id))
                return Task.CompletedTask;

            return RemoveNotification(entry => entry.Retry is { } action && ReferenceEquals(action.Command, command))
                ? retry()
                : Task.CompletedTask;
        });
        Notify(message, severity, new NotificationRetry(id, retryLabel, command));
    }

    private void ClearDownloadRetries(string id, string? retryLabel = null)
    {
        for (int i = 0; i < _notifications.Count; i++)
        {
            var entry = _notifications[i];
            if (entry.Retry is { } retry && retry.GameId == id && (retryLabel is null || retry.Label == retryLabel))
                _notifications[i] = entry with { Retry = null };
        }
    }

    private void AddNotification(string message, NotificationSeverity severity, NotificationRetry? retry = null)
    {
        if (retry is null && _notifications.Any(entry => !entry.IsRead && entry.Message == message && entry.Severity == severity))
            return;

        var notification = new BackgroundNotification(message, severity, DateTime.Now) { Retry = retry };
        int index = _notifications.TakeWhile(entry => entry.Severity > severity).Count();
        _notifications.Insert(index, notification);
        HasNotifications = true;
        if (HighestUnreadNotificationSeverity is not { } highest || severity > highest)
            HighestUnreadNotificationSeverity = severity;
    }

    internal void MarkNotificationsRead()
    {
        if (!HasUnreadNotifications)
            return;

        // 打开通知列表只更新未读状态，历史留在列表中供用户回看。
        for (int index = 0; index < _notifications.Count; index++)
            if (!_notifications[index].IsRead)
                _notifications[index] = _notifications[index] with { IsRead = true };

        HighestUnreadNotificationSeverity = null;
    }

    [RelayCommand]
    private void ClearNotification(BackgroundNotification? notification) =>
        RemoveNotification(entry => ReferenceEquals(entry, notification));

    private bool RemoveNotification(Predicate<BackgroundNotification> matches)
    {
        for (int index = 0; index < _notifications.Count; index++)
        {
            if (!matches(_notifications[index]))
                continue;

            _notifications.RemoveAt(index);
            HasNotifications = _notifications.Count != 0;
            HighestUnreadNotificationSeverity = _notifications.FirstOrDefault(entry => !entry.IsRead)?.Severity;
            return true;
        }

        return false;
    }

    [RelayCommand]
    private void ClearNotifications()
    {
        _notifications.Clear();
        HasNotifications = false;
        HighestUnreadNotificationSeverity = null;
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

internal sealed record HomePage(MainViewModel Model);

internal sealed record LibraryPage(MainViewModel Model);

internal sealed record SettingsPage(MainViewModel Model);

public sealed record NavigationPageContent(MainViewModel Model, NavigationPage Page);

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
