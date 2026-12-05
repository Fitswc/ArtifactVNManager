using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel
{
    internal static readonly TimeSpan PopUpNotifyOpenDelay = TimeSpan.FromMilliseconds(800);
    internal static readonly TimeSpan PopUpNotifyDuration = TimeSpan.FromSeconds(4);
    private const int MaxPopUpNotifications = 3;
    private readonly ObservableCollection<BackgroundActivity> _backgroundActivities = [];
    private readonly ObservableCollection<BackgroundNotification> _notifications = [];

    // 同一游戏的 VNDB 图集和角色头像共用一条下载活动。
    private readonly Dictionary<string, GameImageActivity> _imageActivityRows = [];

    public ReadOnlyObservableCollection<BackgroundActivity> BackgroundActivities { get; }
    public ReadOnlyObservableCollection<BackgroundNotification> Notifications { get; }
    [ObservableProperty] public partial IReadOnlyList<object> PopUpEntries { get; private set; } = [];
    internal event EventHandler? PopUpNotifyRequested;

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

    private Task<T> RunLibraryIoAsync<T>(ActivityPriority priority, string title, Func<T> operation) =>
        RunBackgroundAsync(priority, title, token => Task.Run(operation, token));

    private Task RunLibraryIoAsync(ActivityPriority priority, string title, Action operation) => RunLibraryIoAsync(priority, title, () =>
    {
        operation();
        return true;
    });

    private async Task<T> RunBackgroundAsync<T>(ActivityPriority priority, string title, Func<CancellationToken, Task<T>> operation,
        CancellationTokenSource? cancellation = null, bool showActivity = true, bool notifyErrors = true)
    {
        using var request = cancellation is null ? null : CancellationTokenSource.CreateLinkedTokenSource(_shutdown, cancellation.Token);
        var token = request?.Token ?? _shutdown;
        using var activity = showActivity ? BeginBackgroundActivity(title, cancellation: cancellation, priority: priority) : null;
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
                AddNotification(error.Message, NotificationSeverity.Error, priority.Failure, priority.WillTriggerPopUpNotify);
            throw;
        }
    }

    internal BackgroundActivity BeginBackgroundActivity(string title, int? total = null,
        CancellationTokenSource? cancellation = null, bool isInformation = false, ActivityPriority? priority = null)
    {
#if DEBUG
        Trace.TraceInformation($"Started: {title}");
#endif
        int displayPriority = priority?.Display ?? ActivityPriority.Standard;
        var activity = new BackgroundActivity(this, title, total, cancellation, isInformation)
        {
            Priority = displayPriority,
            WillTriggerPopUpNotify = priority?.WillTriggerPopUpNotify == true
        };
        int index = _backgroundActivities.TakeWhile(entry => entry.Priority >= displayPriority).Count();
        _backgroundActivities.Insert(index, activity);
        IsBackgroundActivityRunning = true;
        if (activity.WillTriggerPopUpNotify)
            RequestPopUp();
        return activity;
    }

    internal void EndBackgroundActivity(BackgroundActivity activity)
    {
        _backgroundActivities.Remove(activity);
        IsBackgroundActivityRunning = _backgroundActivities.Count != 0;
    }

    internal GameImageActivity BeginGameImageActivity(string gameId, string title)
    {
        lock (_imageActivityRows)
        {
            if (_imageActivityRows.TryGetValue(gameId, out var running))
            {
                running.AddReference();
                return running;
            }

            var row = BeginBackgroundActivity($"正在排队：{title} 图片", priority: ActivityPriority.DownloadGameImages);
            var activity = new GameImageActivity(this, _imageDownloads, row, gameId, title, _shutdown);
            _imageActivityRows[gameId] = activity;
            return activity;
        }
    }

    internal bool ReleaseImageActivityRow(GameImageActivity activity)
    {
        lock (_imageActivityRows)
        {
            if (!activity.ReleaseReference())
                return false;

            if (_imageActivityRows.TryGetValue(activity.GameId, out var current) && ReferenceEquals(current, activity))
                _imageActivityRows.Remove(activity.GameId);
            return true;
        }
    }

    private void ReportError(NotificationRule rule, string message, Exception error)
    {
        Trace.TraceError($"{message}{Environment.NewLine}{error}");
        AddNotification($"{message}。{error.Message}", NotificationSeverity.Error, rule.Priority, rule.WillTriggerPopUpNotify);
    }

    internal void Notify(string message, NotificationSeverity severity = NotificationSeverity.Error,
        NotificationRetry? retry = null, NotificationRule? rule = null, bool? willTriggerPopUpNotify = null)
    {
#if DEBUG
        if (severity == NotificationSeverity.Information)
            Trace.TraceInformation(message);
        else if (severity == NotificationSeverity.Warning)
            Trace.TraceWarning(message);
        else
            Trace.TraceError(message);
#endif
        AddNotification(message, severity, rule?.Priority ?? NotificationPriority.ForSeverity(severity),
            willTriggerPopUpNotify ?? rule?.WillTriggerPopUpNotify ?? false, retry);
    }

    private void NotifyDownloadFailure(NotificationRule rule, string id, string retryLabel, string message, NotificationSeverity severity,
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
        Notify(message, severity, new NotificationRetry(id, retryLabel, command), rule);
    }

    private void ClearDownloadRetries(string id, string? retryLabel = null)
    {
        bool popUpChanged = false;
        for (int i = 0; i < _notifications.Count; i++)
        {
            var entry = _notifications[i];
            if (entry.Retry is { } retry && retry.GameId == id && (retryLabel is null || retry.Label == retryLabel))
            {
                _notifications[i] = entry with { Retry = null };
                popUpChanged |= entry.WillTriggerPopUpNotify;
            }
        }
        if (popUpChanged)
            RefreshPopUpEntries();
    }

    private void AddNotification(string message, NotificationSeverity severity, int priority, bool willTriggerPopUpNotify,
        NotificationRetry? retry = null)
    {
        if (retry is null && _notifications.Any(entry => !entry.IsRead && entry.Message == message &&
                entry.Severity == severity && entry.Priority == priority && entry.WillTriggerPopUpNotify == willTriggerPopUpNotify))
            return;

        var notification = new BackgroundNotification(message, severity, DateTime.Now)
        {
            Retry = retry,
            Priority = priority,
            WillTriggerPopUpNotify = willTriggerPopUpNotify
        };
        int index = _notifications.TakeWhile(entry => entry.Priority > priority).Count();
        _notifications.Insert(index, notification);
        HasNotifications = true;
        if (HighestUnreadNotificationSeverity is not { } highest || severity > highest)
            HighestUnreadNotificationSeverity = severity;

        if (willTriggerPopUpNotify)
            RequestPopUp();
    }

    private void RequestPopUp()
    {
        RefreshPopUpEntries(opening: true);
        PopUpNotifyRequested?.Invoke(this, EventArgs.Empty);
    }

    internal void ClearPopUpEntries() => PopUpEntries = [];

    private void RefreshPopUpEntries(bool opening = false)
    {
        if (!opening && PopUpEntries.Count == 0)
            return;

        // 短任务结束后保留在本次弹窗里，直到弹窗收回。
        var activities = _backgroundActivities.Where(entry => entry is { WillTriggerPopUpNotify: true, IsFinished: false })
            .Concat(PopUpEntries.OfType<BackgroundActivity>().Where(entry => entry.IsFinished));

        PopUpEntries =
        [
            .. _notifications.Where(entry => entry is { IsRead: false, WillTriggerPopUpNotify: true })
                .Select(entry => (Item: (object)entry, entry.Timestamp, entry.Priority))
                .Concat(activities.Select(entry => (Item: (object)entry, entry.Timestamp, entry.Priority)))
                .OrderByDescending(entry => entry.Timestamp)
                .Take(MaxPopUpNotifications)
                .OrderByDescending(entry => entry.Priority)
                .Select(entry => entry.Item)
        ];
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
        RefreshPopUpEntries();
    }

    [RelayCommand]
    private void ClearNotification(BackgroundNotification? notification) =>
        RemoveNotification(entry => ReferenceEquals(entry, notification));

    private bool RemoveNotification(Predicate<BackgroundNotification> matches)
    {
        for (int index = 0; index < _notifications.Count; index++)
        {
            var entry = _notifications[index];
            if (!matches(entry))
                continue;

            _notifications.RemoveAt(index);
            HasNotifications = _notifications.Count != 0;
            HighestUnreadNotificationSeverity = _notifications.Where(entry => !entry.IsRead)
                .Select(entry => (NotificationSeverity?)entry.Severity).Max();
            if (entry.WillTriggerPopUpNotify)
                RefreshPopUpEntries();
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
        RefreshPopUpEntries();
    }
}

public sealed partial class BackgroundActivity(
    MainViewModel owner,
    string title,
    int? total,
    CancellationTokenSource? cancellation,
    bool isInformation = false) : ObservableObject, IDisposable
{
    private int _disposed;
    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal int Priority { get; init; }
    internal DateTime Timestamp { get; } = DateTime.Now;
    internal bool WillTriggerPopUpNotify { get; init; }
    public bool IsInformation { get; } = isInformation;
    [ObservableProperty] public partial bool IsFinished { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; } = title;
    // Grows as pipelines report how many images they will fetch, so a bar that starts indeterminate
    // turns into a real 0..N progress once the work is measured.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial int Maximum { get; private set; } = Math.Max(1, total ?? 100);
    private int _declaredTotal = total ?? 0;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial bool IsIndeterminate { get; private set; } = total is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial int Completed { get; private set; }

    /// <summary>Empty while the total is unknown (queued or unmeasured work).</summary>
    public string ProgressText => IsIndeterminate ? string.Empty : $"{Completed} / {Maximum}";

    internal void AddTotal(int count)
    {
        if (IsDisposed || count <= 0)
            return;

        _declaredTotal += count;
        Maximum = Math.Max(1, _declaredTotal);
        IsIndeterminate = false;
    }

    internal void ReportProgress(int? percent)
    {
        if (IsDisposed)
            return;
        if (percent is { } value)
            Completed = value;
        IsIndeterminate = percent is null;
    }

    internal void Rename(string title)
    {
        if (!IsDisposed)
            Title = title;
    }

    internal void Advance()
    {
        if (!IsDisposed)
            Completed++;
    }

    // 下载回调可能在后台线程。低优先级更新避免挤占界面动画，同一位置跳过已结束活动。
    internal void PostUpdate(Action<BackgroundActivity> update) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsDisposed)
            update(this);
    }, DispatcherPriority.Background);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool CanCancel { get; private set; } = cancellation?.IsCancellationRequested == false;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (IsDisposed)
            return;

        CanCancel = false;
        cancellation?.Cancel();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (Dispatcher.UIThread.CheckAccess())
            Finish();
        else
            Dispatcher.UIThread.Post(Finish, DispatcherPriority.Background);

        void Finish()
        {
            CanCancel = false;
            IsFinished = true;
            owner.EndBackgroundActivity(this);
        }
    }
}

// 数值越大，条目在对应列表中越靠前。通知圆环仍根据最高未读严重程度显示。
internal readonly record struct NotificationRule(int Priority, bool WillTriggerPopUpNotify = false);

internal static class NotificationPriority
{
    private const int Information = 100;
    private const int Warning = 200;
    internal const int Error = 300;

    internal static readonly NotificationRule LibraryScanCompleted = new(Information); // 本地游戏扫描完成
    internal static readonly NotificationRule GameMetadataUpdated = new(Information); // 游戏信息已更新
    internal static readonly NotificationRule VndbPlayStateSyncResult = new(Information); // VNDB 游玩状态同步结果
    internal static readonly NotificationRule OpeningVideoDownloadCancelled = new(Information); // OP 视频下载已取消
    internal static readonly NotificationRule VideoToolInstalled = new(Information); // 视频下载工具已安装

    internal static readonly NotificationRule AddedGameCoverUnavailable = new(Warning); // 游戏已添加，封面暂不可用
    internal static readonly NotificationRule UpdatedGameCoverUnavailable = new(Warning); // 游戏信息已更新，封面暂不可用
    internal static readonly NotificationRule ScraperConfigurationReadFailed = new(Warning); // 无法读取刮削源配置
    internal static readonly NotificationRule VndbArtworkRetriesExhausted = new(Warning); // VNDB 图片下载失败，已达重试上限
    internal static readonly NotificationRule VndbArtworkDownloadFailed = new(Warning); // VNDB 图片下载失败
    internal static readonly NotificationRule VndbArtworkRetryScheduled = new(Warning); // VNDB 图片下载失败，等待自动重试
    internal static readonly NotificationRule CharacterArtworkDownloadFailed = new(Warning); // 角色图像下载失败
    internal static readonly NotificationRule VndbTokenRequired = new(Warning); // 需在设置中保存 VNDB API Token
    internal static readonly NotificationRule VndbPlayStateReadFailed = new(Warning); // 无法读取 VNDB 游玩状态
    internal static readonly NotificationRule GameRemovalCleanupDeferred = new(Warning); // 游戏已移除，数据文件夹待清理
    internal static readonly NotificationRule MissingLaunchPath = new(Warning, WillTriggerPopUpNotify: true); // 游戏启动路径已失效
    internal static readonly NotificationRule InvalidVndbToken = new(Warning); // VNDB API Token 格式无效
    internal static readonly NotificationRule OpeningVideoFileMissing = new(Warning); // OP 视频文件已移动或删除

    internal static readonly NotificationRule InitializationFailed = new(Error); // 无法初始化本地数据
    internal static readonly NotificationRule AddGameFailed = new(Error); // 无法添加游戏或应用刮削结果
    internal static readonly NotificationRule CoverDecodeFailed = new(Error); // 刮削封面解码失败
    internal static readonly NotificationRule LibraryActionFailed = new(Error); // 游戏库操作失败
    internal static readonly NotificationRule LibraryRefreshFailed = new(Error); // 无法刷新游戏库
    internal static readonly NotificationRule GameLaunchFailed = new(Error, WillTriggerPopUpNotify: true); // 无法启动游戏
    internal static readonly NotificationRule PlaytimeRecordFailed = new(Error); // 无法记录游玩时长
    internal static readonly NotificationRule GameDetailsVndbSyncFailed = new(Error); // 详情页同步 VNDB 游玩状态失败
    internal static readonly NotificationRule GameSourcePageOpenFailed = new(Error); // 无法打开游戏来源网页
    internal static readonly NotificationRule ScraperConfigurationOpenFailed = new(Error); // 无法打开刮削源配置
    internal static readonly NotificationRule PluginToggleFailed = new(Error); // 无法切换插件
    internal static readonly NotificationRule ThemeSaveFailed = new(Error); // 无法保存主题设置
    internal static readonly NotificationRule GpuAccelerationSaveFailed = new(Error); // 无法保存 GPU 加速设置
    internal static readonly NotificationRule VndbTokenSaveFailed = new(Error); // 无法保存 VNDB Token
    internal static readonly NotificationRule DownloadSettingsSaveFailed = new(Error); // 无法保存下载设置
    internal static readonly NotificationRule TranslationSettingsSaveFailed = new(Error); // 无法保存翻译设置
    internal static readonly NotificationRule YtDlpConcurrentFragmentsSaveFailed = new(Error); // 无法保存并发分片设置
    internal static readonly NotificationRule HlsSegmentConcurrencySaveFailed = new(Error); // 无法保存 HLS 分段并发设置
    internal static readonly NotificationRule VideoDecodeModeSaveFailed = new(Error); // 无法保存视频解码方式
    internal static readonly NotificationRule OpeningVideoEndBehaviorSaveFailed = new(Error); // 无法保存 OP 结束行为
    internal static readonly NotificationRule OpeningVideoSettingsSaveFailed = new(Error); // 无法保存 OP 主页设置
    internal static readonly NotificationRule DetailTagsSaveFailed = new(Error); // 无法保存详情页标签按钮开关
    internal static readonly NotificationRule OpeningVideoResumeFailed = new(Error); // 无法恢复 OP 视频下载
    internal static readonly NotificationRule OpeningVideoDownloadTimedOut = new(Error, WillTriggerPopUpNotify: true); // OP 视频下载超时
    internal static readonly NotificationRule OpeningVideoSaveFailed = new(Error); // 无法保存 OP 视频
    internal static readonly NotificationRule OpeningVideoDownloadFailed = new(Error, WillTriggerPopUpNotify: true); // OP 视频下载失败，可重试
    internal static readonly NotificationRule HomeVideoStartFailed = new(Error); // 无法启动主页视频播放
    internal static readonly NotificationRule HomeVideoPlaybackFailed = new(Error); // 主页视频播放失败

    internal static int ForSeverity(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Information => Information,
        NotificationSeverity.Warning => Warning,
        _ => Error
    };
}

// Display 控制活动列表顺序，Failure 控制通用失败通知的顺序。开启主动弹窗后，活动登记和通用失败通知都可弹出。
internal readonly record struct ActivityPriority(
    int Display,
    int Failure = NotificationPriority.Error,
    bool WillTriggerPopUpNotify = false)
{
    private const int Preview = 50;
    internal const int Standard = 100;
    private const int Foreground = 200;

    internal static readonly ActivityPriority InitializeStorage = new(Foreground); // 初始化本地存储
    internal static readonly ActivityPriority ReadGameForEdit = new(Standard); // 读取待编辑的游戏信息
    internal static readonly ActivityPriority ReadGameDetails = new(Standard); // 读取详情页游戏资料
    internal static readonly ActivityPriority ScanLocalGames = new(Foreground); // 扫描本地游戏文件夹
    internal static readonly ActivityPriority ImportScannedGames = new(Foreground); // 写入批量扫描结果
    internal static readonly ActivityPriority AddGame = new(Foreground); // 添加游戏
    internal static readonly ActivityPriority ApplyScrapedMetadata = new(Foreground); // 更新刮削资料
    internal static readonly ActivityPriority ReadScraperConfiguration = new(Standard); // 读取刮削源配置
    internal static readonly ActivityPriority SearchMetadata = new(Standard); // 搜索游戏信息
    internal static readonly ActivityPriority ReadScraperMetadata = new(Standard); // 读取刮削源游戏详情
    internal static readonly ActivityPriority DownloadScraperImage = new(Preview); // 下载刮削源图片
    internal static readonly ActivityPriority DownloadCover = new(Standard); // 下载游戏封面
    internal static readonly ActivityPriority PreviewCover = new(Preview); // 加载游戏封面预览
    internal static readonly ActivityPriority ReadVndbGallery = new(Preview); // 读取 VNDB 图片库
    internal static readonly ActivityPriority DownloadGameImages = new(Standard, 300, true); // 排队或下载游戏图片
    internal static readonly ActivityPriority DownloadVndbPlayState = new(Standard); // 下载 VNDB 游玩状态
    internal static readonly ActivityPriority SaveVndbPlayState = new(Foreground); // 写入 VNDB 游玩状态
    internal static readonly ActivityPriority SaveGame = new(Foreground); // 保存游戏信息
    internal static readonly ActivityPriority SavePlayStatus = new(Foreground); // 更新游玩状态
    internal static readonly ActivityPriority RemoveGames = new(Foreground, 300, true); // 从库中移除游戏
    internal static readonly ActivityPriority RefreshLibrary = new(Standard); // 刷新游戏库
    internal static readonly ActivityPriority SaveTheme = new(Standard); // 保存主题设置
    internal static readonly ActivityPriority TogglePlugin = new(Standard); // 更新插件状态
    internal static readonly ActivityPriority SearchOpeningVideo = new(Standard); // 搜索 OP 视频
    internal static readonly ActivityPriority DownloadOpeningVideo = new(Standard, 300, true); // 排队或下载 OP 视频
    internal static readonly ActivityPriority InstallVideoTool = new(Standard); // 安装视频下载工具
    internal static readonly ActivityPriority BatchMetadataSearch = new(Standard); // 批量搜索游戏信息
    internal static readonly ActivityPriority BatchThumbnails = new(Preview); // 加载批量导入缩略图
    internal static readonly ActivityPriority BatchImport = new(Foreground); // 准备批量导入
}
