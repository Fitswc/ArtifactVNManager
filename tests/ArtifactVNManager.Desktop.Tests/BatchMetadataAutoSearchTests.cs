using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Views;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class BatchMetadataAutoSearchTests
{
    [Fact]
    public Task SwitchingGamesSearchesOnceAndKeepsTheCheckedMatchWhenRefreshed() => RunAsync(async desktop =>
    {
        var requests = new ConcurrentDictionary<string, int>();
        var source = new SearchSource((query, _) =>
        {
            int count = requests.AddOrUpdate(query, 1, (_, previous) => previous + 1);
            return Task.FromResult(Result(query, $"{query} · {count}"));
        });
        var window = OpenWindow(desktop, source, 2);
        var pending = Control<ListBox>(window, "PendingGames");
        var results = Control<ListBox>(window, "SearchResults");
        var second = Assert.IsType<BatchMatchRow>(pending.Items[1]);
        await desktop.WaitUntilAsync(() => window.IsLoaded, "batch window loaded");

        pending.SelectedIndex = 1;
        await desktop.WaitUntilAsync(() => ShowsResult(results, "游戏 1 · 1"), "automatic search for the second game");
        await desktop.WaitUntilAsync(() => results.GetVisualDescendants().OfType<CheckBox>().Any(), "available match checkbox");
        Click(Assert.Single(results.GetVisualDescendants().OfType<CheckBox>()));
        Assert.NotNull(second.Match);

        pending.SelectedIndex = 0;
        await desktop.WaitUntilAsync(() => ShowsResult(results, "游戏 0 · 1"), "automatic search for the first game");
        pending.SelectedIndex = 1;
        await desktop.WaitUntilAsync(() => ShowsResult(results, "游戏 1 · 2")
            && results.GetVisualDescendants().OfType<CheckBox>().Any(box => box.IsChecked == true), "refreshed result stays matched");
        Assert.Same(results.Items[0], second.Match);
        Assert.Equal(1, requests["游戏 0"]);
        Assert.Equal(2, requests["游戏 1"]);
    });

    [Fact]
    public Task SwitchingDuringASearchCancelsItAndShowsOnlyTheLatestGame() => RunAsync(async desktop =>
    {
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new SearchSource(async (query, token) =>
        {
            if (query == "游戏 1")
            {
                slowStarted.SetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    cancelled.SetResult();
                }
                return Result(query, "过期结果");
            }
            return Result(query, query);
        });
        var window = OpenWindow(desktop, source, 3);
        var pending = Control<ListBox>(window, "PendingGames");
        var results = Control<ListBox>(window, "SearchResults");
        await desktop.WaitUntilAsync(() => window.IsLoaded, "batch window loaded");

        pending.SelectedIndex = 1;
        await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
        pending.SelectedIndex = 2;

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
        await desktop.WaitUntilAsync(() => ShowsResult(results, "游戏 2"), "automatic search for the latest selection");
        Assert.Empty(Assert.IsType<BatchMatchRow>(pending.Items[1]).Results);
        Assert.Equal("游戏 2", Control<TextBox>(window, "SearchTitle").Text);
    });

    private static bool ShowsResult(ListBox results, string title) => results.IsEnabled
        && results.Items is [ScraperSearchRow row] && row.Title == title;

    private static BatchMetadataWindow OpenWindow(TestDesktop desktop, IMetadataScraper source, int count)
    {
        var candidates = Enumerable.Range(0, count).Select(index =>
        {
            string executable = desktop.CreateFile(Path.Combine($"game-{index}", "start.exe"));
            return new GameScanCandidate($"游戏 {index}", Path.GetDirectoryName(executable)!, executable, null, false, false, false);
        }).ToArray();
        var window = new BatchMetadataWindow(desktop.Model, candidates, [source], null);
        window.Show(desktop.Window);
        return window;
    }

    private static ScraperSearchResult Result(string id, string title) => new([new ScrapedGame("fixture", id, title)]);

    private sealed class SearchSource(Func<string, CancellationToken, Task<ScraperSearchResult>> search) : IMetadataScraper
    {
        public string Id => "fixture";
        public string Name => "Fixture";

        public Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken) => search(title, cancellationToken);

        public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The fixture has no images.");
    }
}
