using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class BatchMetadataWindow : WorkWindow
{
    private const int CoverCacheBudget = 32 * 1024 * 1024;
    private const int MaxParallelThumbnailDetails = 3;
    private readonly MainViewModel? _library;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _thumbnailDetailSlots = new(MaxParallelThumbnailDetails, MaxParallelThumbnailDetails);
    private readonly ArtworkPreviewSession _artworkPreviews;
    private readonly BatchMatchRow[] _rows = [];

    private readonly DispatcherTimer _selectionSearch = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(120)
    };

    private CancellationTokenSource? _searchRequest;
    private Task? _searchCancellation;
    private BackgroundActivity? _thumbnailActivity;
    private int _activeThumbnailLoads;
    private BatchMatchRow? _queuedSelectionSearch;
    private bool _searchingAll;
    private bool _importing;
    private bool _committing;
    private bool _closed;
    internal GameScanImportResult? ImportResult { get; private set; }

    public BatchMetadataWindow()
    {
        InitializeComponent();
        _artworkPreviews = new ArtworkPreviewSession(_lifetime.Token);
        SearchResults.SetValue(RemoteArtworkThumbnail.PreviewCacheProperty, _artworkPreviews.Bitmaps);
        _selectionSearch.Tick += RefreshSelectedGame;
    }

    internal BatchMetadataWindow(MainViewModel library, IReadOnlyList<GameScanCandidate> candidates,
        IReadOnlyList<IMetadataScraper> sources, string? sourceWarning) : this()
    {
        _library = library;
        _rows = candidates.Select(candidate => new BatchMatchRow(candidate)).ToArray();
        SourceWarning.Text = sourceWarning;
        SourceWarning.IsVisible = sourceWarning is not null;
        SearchSource.ItemsSource = sources;
        SearchSource.SelectedIndex = sources.Count == 0 ? -1 : 0;
        PendingGames.ItemsSource = _rows;
        PendingGames.SelectedIndex = _rows.Length == 0 ? -1 : 0;
        library.PropertyChanged += OnLibraryPropertyChanged;
        UpdateActions();
        ShowMatchCount();
    }

    private BatchMatchRow? CurrentGame => PendingGames.SelectedItem as BatchMatchRow;
    private IMetadataScraper? CurrentSource => SearchSource.SelectedItem as IMetadataScraper;

    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HomeOpeningVideoEnabled))
            UpdateActions();
    }

    private void SelectGame(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || !ReferenceEquals(e.Source, PendingGames))
            return;

        var game = CurrentGame;
        SearchTitle.Text = game?.Query;
        ShowResults();
        StopSelectionSearch();

        if (!IsLoaded || _closed || _importing || _searchingAll)
            return;

        CancelSearch();
        if (game is not null)
            _selectionSearch.Start();
    }

    private async void RefreshSelectedGame(object? sender, EventArgs e)
    {
        _selectionSearch.Stop();
        if (CurrentGame is not { } game)
            return;

        if (_searchRequest is not null)
            _queuedSelectionSearch = game;
        else
            await SearchAsync([game]);
    }

    private void StopSelectionSearch()
    {
        _selectionSearch.Stop();
        _queuedSelectionSearch = null;
    }

    private void CancelSearch()
    {
        if (_searchRequest is { IsCancellationRequested: false } request)
        {
            _searchCancellation = request.CancelAsync();
        }
    }

    private void ChangeSource(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
            return;

        StopSelectionSearch();
        foreach (var row in _rows)
            row.ClearSearch();
        ShowResults();
    }

    private void ChangeQuery(object? sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || CurrentGame is not { } game || game.Query == SearchTitle.Text)
            return;

        StopSelectionSearch();
        game.Query = SearchTitle.Text ?? "";
        game.ClearSearch();
        ShowResults();
    }

    private void ShowResults()
    {
        var game = CurrentGame;
        if (!ReferenceEquals(SearchResults.ItemsSource, game?.Results))
            SearchResults.ItemsSource = game?.Results;
        SearchResults.SelectedItem = game?.Match is { } match && game.Results.Contains(match) ? match : null;
        SearchStatus.Text = CurrentSource is null ? "当前没有启用的刮削源。"
            : game?.SearchSummary ?? "搜索当前游戏，或搜索所有未匹配的游戏。";
        UpdateActions();
    }

    private async void SearchSelected(object? sender, RoutedEventArgs e)
    {
        if (CurrentGame is { } game)
            await SearchAsync([game]);
    }

    private async void SearchOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CurrentGame is { } game)
        {
            e.Handled = true;
            await SearchAsync([game]);
        }
    }

    private async void SearchAllOrStop(object? sender, RoutedEventArgs e)
    {
        StopSelectionSearch();
        if (_searchRequest is not null)
        {
            CancelSearch();
            return;
        }

        await SearchAsync(_rows.Where(row => row.Match is null).ToArray(), searchAll: true);
    }

    private async Task SearchAsync(IReadOnlyList<BatchMatchRow> games, bool searchAll = false)
    {
        if (_closed || _library is null || _importing || _searchRequest is not null || CurrentSource is not { } source)
            return;
        StopSelectionSearch();
        var pending = games.Where(game => !string.IsNullOrWhiteSpace(game.Query)).ToArray();
        if (pending.Length == 0)
            return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _searchRequest = request;
        _searchingAll = searchAll;
        Failure.IsVisible = false;
        UpdateActions();
        try
        {
            using var activity = _library.BeginBackgroundActivity("Batch searching game info", pending.Length, request,
                priority: ActivityPriority.BatchMetadataSearch);
            for (int index = 0; index < pending.Length; index++)
            {
                request.Token.ThrowIfCancellationRequested();
                var game = pending[index];
                BatchStatus.Text = $"正在搜索 {index + 1} / {pending.Length} · {game.Title}";
                if (game == CurrentGame)
                    SearchStatus.Text = game.Results.Count > 0 ? "正在刷新结果…" : "正在搜索…";

                bool keepSearching;
                try
                {
                    keepSearching = await SearchGameAsync(game, source, request);
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested)
                {
                    if (game.Results.Count == 0)
                        game.SearchSummary = "搜索已停止。";
                    if (!_closed && game == CurrentGame)
                        ShowResults();
                    break;
                }

                if (_closed)
                    break;
                activity.ReportProgress(index + 1);
                if (game == CurrentGame)
                    ShowResults();
                if (!keepSearching)
                    break;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            try
            {
                if (_searchCancellation is { } cancellation)
                    await cancellation;
            }
            finally
            {
                _searchCancellation = null;
                _searchRequest = null;
                _searchingAll = false;
                // 等取消回调退出后再释放请求，并只搜索仍被选中的待处理项。
                var next = _queuedSelectionSearch;
                _queuedSelectionSearch = null;
                if (!_closed)
                {
                    UpdateActions();
                    ShowMatchCount();
                    if (next is not null && next == CurrentGame)
                        _ = SearchAsync([next]);
                }
            }
        }
    }

    private async Task<bool> SearchGameAsync(BatchMatchRow game, IMetadataScraper source, CancellationTokenSource request)
    {
        try
        {
            var result = await _library!.SearchMetadataAsync(source, game.Query, request, showActivity: false);
            request.Token.ThrowIfCancellationRequested();
            UpdateSearchResults(game, source, result.Games);
            if (game.Match is { } previous && previous.Scraper.Id == source.Id
                && game.Results.FirstOrDefault(row => row.Game.Id == previous.Game.Id) is { } refreshed)
                game.Match = refreshed;
            game.SearchSummary = game.Results.Count == 0 ? "没有找到匹配结果，可修改标题重试。"
                : result.More ? $"显示前 {game.Results.Count} 条结果。" : $"找到 {game.Results.Count} 条结果。";
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.TooManyRequests)
        {
            game.SearchSummary = $"{source.Name} 请求过于频繁，请稍后重试。";
            if (!_closed)
                ShowError(game.SearchSummary);
            return false;
        }
        catch (OperationCanceledException) when (!request.IsCancellationRequested)
        {
            game.SearchSummary = "搜索超时，请重试。";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException)
        {
            game.SearchSummary = $"无法读取 {source.Name} 的结果，请重试。";
        }
        return true;
    }

    private void UpdateSearchResults(BatchMatchRow game, IMetadataScraper source, IReadOnlyList<ScrapedGame> results)
    {
        var rows = game.Results;
        var previous = rows.ToLookup(row => (row.Game.SourceId, row.Game.Id));
        var retained = new HashSet<ScraperSearchRow>();
        var next = new ScraperSearchRow[results.Count];
        for (int index = 0; index < results.Count; index++)
        {
            var item = results[index];
            var existing = previous[(item.SourceId, item.Id)].FirstOrDefault(row => ReferenceEquals(row.Scraper, source) && SameSearchResult(row.Game, item) && retained.Add(row));
            next[index] = existing ?? new ScraperSearchRow(source, item,
                (row, cancellation) => ReadThumbnailDetailsAsync(game, row, cancellation), TrackThumbnailLoadAsync, _artworkPreviews);
        }

        for (int index = rows.Count - 1; index >= 0; index--)
            if (!retained.Contains(rows[index]))
                rows.RemoveAt(index);

        for (int index = 0; index < next.Length; index++)
        {
            if (index < rows.Count && ReferenceEquals(rows[index], next[index]))
                continue;

            int previousIndex = rows.IndexOf(next[index]);
            if (previousIndex < 0)
                rows.Insert(index, next[index]);
            else
                rows.Move(previousIndex, index);
        }
    }

    private static bool SameSearchResult(ScrapedGame first, ScrapedGame second)
    {
        if (first == second)
            return true;

        return first with { Details = null } == second with { Details = null }
            && first.Details is { } left && second.Details is { } right
            && left with { Tags = null, Characters = null, VoiceStaff = null, Aliases = null }
            == right with { Tags = null, Characters = null, VoiceStaff = null, Aliases = null }
            && SameItems(left.Tags, right.Tags) && SameItems(left.Characters, right.Characters)
            && SameItems(left.VoiceStaff, right.VoiceStaff) && SameItems(left.Aliases, right.Aliases);

        static bool SameItems<T>(T[]? left, T[]? right) => ReferenceEquals(left, right)
            || left is not null && right is not null && left.SequenceEqual(right);
    }

    private async Task<Bitmap?> TrackThumbnailLoadAsync(Func<Task<Bitmap?>> load)
    {
        if (_closed)
            return null;

        _thumbnailActivity ??= _library!.BeginBackgroundActivity("正在加载缩略图", priority: ActivityPriority.BatchThumbnails);
        _activeThumbnailLoads++;
        try
        {
            return await load();
        }
        finally
        {
            if (--_activeThumbnailLoads == 0)
                EndThumbnailActivity();
        }
    }

    private void EndThumbnailActivity()
    {
        _thumbnailActivity?.Dispose();
        _thumbnailActivity = null;
    }

    private async Task<ScrapedGame> ReadThumbnailDetailsAsync(BatchMatchRow game, ScraperSearchRow match, CancellationTokenSource request)
    {
        await _thumbnailDetailSlots.WaitAsync(request.Token);
        try
        {
            return await ReadMatchDetailsAsync(game, match, request);
        }
        finally
        {
            _thumbnailDetailSlots.Release();
        }
    }

    private async Task<ScrapedGame> ReadMatchDetailsAsync(BatchMatchRow game, ScraperSearchRow match, CancellationTokenSource request)
    {
        var metadata = await _library!.ReadScraperDetailsAsync(match, request, showActivity: false);
        if (match.Scraper is not MixedScraper mixed || ScraperCover.HasAddress(metadata))
            return metadata;

        var names = GameNames.Keys(metadata);
        if (game.Results.Any(other => other != match && names.Overlaps(GameNames.Keys(other.Metadata))))
            return metadata;

        return await mixed.FindMissingCoverAsync(metadata, request.Token);
    }

    private void ToggleMatch(object? sender, RoutedEventArgs e)
    {
        if (CurrentGame is not { } game || sender is not CheckBox { DataContext: ScraperSearchRow match } checkBox
            || !game.Results.Contains(match))
            return;

        if (checkBox.IsChecked == true)
        {
            game.Match = match;
            SearchResults.SelectedItem = match;
        }
        else if (game.Match == match)
            game.Match = null;

        ShowMatchCount();
        UpdateActions();
    }

    private void ClearMatch(object? sender, RoutedEventArgs e)
    {
        if (CurrentGame is { } game)
        {
            game.Match = null;
            ShowMatchCount();
            UpdateActions();
        }
    }

    private async void Import(object? sender, RoutedEventArgs e)
    {
        if (_closed || _library is null || _importing || _searchRequest is not null || _rows.Length == 0)
            return;

        StopSelectionSearch();
        _importing = true;
        Failure.IsVisible = false;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        UpdateActions();
        var token = request.Token;
        try
        {
            IReadOnlyDictionary<string, OpeningVideoChoice>? openingVideos = null;
            if (_library.HomeOpeningVideoEnabled)
            {
                var picker = new AddGameWindow(_library, _rows) { RequestedThemeVariant = ActualThemeVariant };
                await ShowNextStepAsync(picker);
                token.ThrowIfCancellationRequested();
                openingVideos = picker.BatchOpeningVideoChoices;
                if (openingVideos is null)
                    return;
            }

            // 预算限制随整批条目保留到提交的封面字节。超额时丢弃封面数据，仍保留待入库条目。
            int remainingCoverBytes = CoverCacheBudget;
            bool hasUncachedCovers = false;
            var imports = new List<ScannedGameImport>(_rows.Length);
            using (var activity = _library.BeginBackgroundActivity("Preparing batch import", _rows.Length, request,
                priority: ActivityPriority.BatchImport))
            {
                foreach (var group in _rows.Chunk(_library.ImageDownloadConcurrency))
                {
                    token.ThrowIfCancellationRequested();
                    bool downloadCovers = remainingCoverBytes > 0;
                    BatchStatus.Text = $"正在准备入库 {activity.Completed} / {_rows.Length}";
                    var work = Array.ConvertAll(group, row => PrepareImportAsync(row, downloadCovers, request, activity));
                    var prepared = await Task.WhenAll(work);

                    foreach (var (item, hasCover) in prepared)
                    {
                        if (item.Cover is { } cover && cover.Length <= remainingCoverBytes)
                        {
                            remainingCoverBytes -= cover.Length;
                            imports.Add(item);
                            continue;
                        }

                        hasUncachedCovers |= hasCover;
                        imports.Add(item.Cover is null ? item : item with { Cover = null });
                    }
                }
            }

            token.ThrowIfCancellationRequested();
            // 取消只影响提交前的准备工作。写入开始后等待仓库事务完成。
            _committing = true;
            BatchStatus.Text = "正在写入游戏库…";
            UpdateActions();
            var ids = await _library.ImportScannedGamesAsync(imports, openingVideos);
            ImportResult = new GameScanImportResult(ids, imports.Count, hasUncachedCovers);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_closed)
                ShowError(error.Message);
        }
        finally
        {
            _committing = _importing = false;
            if (!_closed)
            {
                UpdateActions();
                ShowMatchCount();
            }
        }

        if (ImportResult is not null)
            Close();
    }

    private async Task<(ScannedGameImport Import, bool HasCover)> PrepareImportAsync(BatchMatchRow row, bool downloadCover,
        CancellationTokenSource request, BackgroundActivity activity)
    {
        request.Token.ThrowIfCancellationRequested();
        ScrapedGame? metadata = null;
        byte[]? cover = null;
        bool hasCover = false;
        if (row.Match is { } match)
        {
            metadata = match.LoadedDetails ?? await ReadMatchDetailsAsync(row, match, request);
            var selected = match.PreviewedCover;
            hasCover = selected is not null || ScraperCover.HasAddress(metadata);
            if (hasCover && downloadCover)
                cover = await _library!.ReadCoverForImportAsync(match.Scraper, metadata, request, showActivity: false);
        }

        activity.Advance();
        if (!_closed)
            BatchStatus.Text = $"正在准备入库 {activity.Completed} / {_rows.Length}";
        return (new ScannedGameImport(row.Candidate, metadata, cover), hasCover);
    }

    private void UpdateActions()
    {
        if (!IsInitialized)
            return;

        bool searching = _searchRequest is not null;
        bool idle = !_importing && !searching;
        bool canUseResults = idle || !_importing && !_searchingAll && CurrentGame?.Results.Count > 0;
        PendingGames.IsEnabled = !_importing;
        SearchResults.IsEnabled = canUseResults;
        SearchSource.IsEnabled = idle && SearchSource.ItemCount > 0;
        SearchTitle.IsEnabled = idle && CurrentGame is not null && CurrentSource is not null;
        SearchButton.IsEnabled = SearchTitle.IsEnabled && !string.IsNullOrWhiteSpace(CurrentGame?.Query);
        SearchAllButton.Content = searching ? "停止搜索" : "搜索全部";
        SearchAllButton.IsEnabled = !_importing && (searching || CurrentSource is not null
            && _rows.Any(row => row.Match is null && !string.IsNullOrWhiteSpace(row.Query)));
        ClearMatchButton.IsEnabled = canUseResults && CurrentGame?.Match is not null;
        ImportButton.Content = _library?.HomeOpeningVideoEnabled == true ? "下一步" : "添加到游戏库";
        ImportButton.IsEnabled = idle && _rows.Length > 0;
        BackButton.IsEnabled = !_committing;
    }

    private void ShowMatchCount()
    {
        int matched = _rows.Count(row => row.Match is not null);
        BatchStatus.Text = $"已匹配 {matched} / {_rows.Length} 款"
            + (matched < _rows.Length ? " · 未匹配游戏按扫描信息入库" : "");
    }

    private void ShowError(string message)
    {
        Failure.Text = message;
        Failure.IsVisible = true;
    }

    private void Back(object? sender, RoutedEventArgs e) => Close();

    internal override bool PreventsClosing => _committing;

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        StopSelectionSearch();
        SearchResults.ClearValue(RemoteArtworkThumbnail.PreviewCacheProperty);
        if (_library is not null)
            _library.PropertyChanged -= OnLibraryPropertyChanged;
        EndThumbnailActivity();
        _lifetime.Cancel();
        _artworkPreviews.Clear();
        _lifetime.Dispose();
        base.OnClosed(e);
    }
}
