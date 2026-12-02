using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Views;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class BatchArtworkDownloadTests
{
    private static readonly byte[] Landscape =
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAASCAIAAAC1qksFAAAAH0lEQVR4nGOonLSWpohh1IJRC0YtGLVg1IJRC+hhAQBlot4ukkyfFAAAAABJRU5ErkJggg==");

    [Fact]
    public Task PreparingBatchDownloadsCoversInParallelAndImportsRowsWithoutACover()
    {
        var started = Enumerable.Range(0, 4).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scraper = new CoverScraper(async (address, token) =>
        {
            int index = int.Parse(Path.GetFileNameWithoutExtension(address.AbsolutePath), System.Globalization.CultureInfo.InvariantCulture);
            started[index].SetResult();
            await release.Task.WaitAsync(token);
            if (index == 3)
                throw new HttpRequestException("Cover unavailable.");
            return Landscape;
        });

        return RunAsync(async desktop =>
        {
            var candidates = Enumerable.Range(0, 4).Select(index => Candidate(desktop, index)).ToArray();
            var window = new BatchMetadataWindow(desktop.Model, candidates, [scraper], null);
            var rows = Control<ListBox>(window, "PendingGames").Items.Cast<BatchMatchRow>().ToArray();
            for (int index = 0; index < rows.Length; index++)
            {
                var game = new ScrapedGame(scraper.Id, $"cover-{index}", rows[index].Title,
                    CoverThumbnail: new Uri($"https://example.com/{index}.png"));
                rows[index].Match = new ScraperSearchRow(scraper, game);
            }
            window.Show(desktop.Window);
            try
            {
                Click(Control<Button>(window, "ImportButton"));
                await Task.WhenAll(started.Take(3).Select(item => item.Task)).WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.False(started[3].Task.IsCompleted);
                Assert.Empty(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
                Assert.Contains(desktop.Model.BackgroundActivities, activity => activity.Title == "Preparing batch import");
            }
            finally
            {
                release.TrySetResult();
            }

            await desktop.WaitUntilAsync(() => !window.IsVisible && window.ImportResult is not null, "batch added with parallel covers");
            var result = Assert.IsType<GameScanImportResult>(window.ImportResult);
            Assert.Equal(4, result.Ids.Count);
            Assert.True(result.HasUncachedCovers);
            var saved = desktop.Databases.ReadLibraryGames(desktop.Cancellation);
            Assert.Equal(3, saved.Count(game => File.Exists(game.CoverPath)));
            Assert.Null(Assert.Single(saved, game => game.Title == candidates[3].Title).CoverPath);
        });
    }

    [Fact]
    public Task BatchImportDrainsBothDownloadQueuesAtTheirConfiguredLimits()
    {
        const int gameCount = 6;
        const int galleryLimit = 2;
        const int portraitLimit = 4;
        var firstGalleryRequests = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstPortraitRequests = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int galleryRequests = 0;
        int portraitRequests = 0;
        int throttledGalleryQueries = 0;

        return RunAsync(async desktop =>
        {
            desktop.Model.ImageDownloadConcurrencyInput = galleryLimit;
            desktop.Model.PortraitDownloadConcurrencyInput = portraitLimit;
            await desktop.Model.SaveDownloadSettingsCommand.ExecuteAsync(null);
            var settings = await desktop.Config.ReadSettingsAsync(desktop.Cancellation);
            Assert.Equal(galleryLimit, settings.ImageDownloadConcurrency);
            Assert.Equal(portraitLimit, settings.PortraitDownloadConcurrency);

            var batch = Enumerable.Range(0, gameCount).Select(index =>
            {
                var candidate = Candidate(desktop, index);
                var character = new GameCharacter("主角", null, Image: new Uri($"https://cdn.ymgal.games/portrait-{index}.png"));
                var metadata = new ScrapedGame("vndb", $"v{17 + index}", candidate.Title,
                    Details: new ScrapedGameDetails(Characters: [character]));
                return new ScannedGameImport(candidate, metadata);
            }).ToArray();

            var ids = await desktop.Model.ImportScannedGamesAsync(batch);
            Assert.Equal(batch.Length, ids.Count);
            using var portraitWait = CancellationTokenSource.CreateLinkedTokenSource(desktop.Cancellation);
            Task<Bitmap?> visiblePortrait;
            try
            {
                await Task.WhenAll(firstGalleryRequests.Task, firstPortraitRequests.Task)
                    .WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.Equal(galleryLimit, Volatile.Read(ref galleryRequests));
                Assert.Equal(portraitLimit, Volatile.Read(ref portraitRequests));
                var activities = desktop.Model.BackgroundActivities;
                Assert.Equal(galleryLimit, activities.Where(activity => activity.Title.StartsWith("下载 VNDB 图片 · ")).Select(activity => activity.Title).Distinct().Count());
                Assert.True(activities.Where(activity => activity.Title.StartsWith("下载角色图像 · ")).Select(activity => activity.Title).Distinct().Count() >= portraitLimit);
                visiblePortrait = desktop.Model.LoadCharacterPortraitAsync(ids[0], new Uri("https://cdn.ymgal.games/portrait-0.png"), 0, portraitWait);
            }
            finally
            {
                release.TrySetResult();
            }

            var saved = desktop.Databases.ReadLibraryGames(desktop.Cancellation);
            await desktop.WaitUntilAsync(() => saved.All(game => File.Exists(Path.Combine(
                desktop.Games.VndbArtworkDirectory(game.Id, game.VndbId!), VndbArtworkStore.CompleteMarker))), "all batch galleries cached");
            var galleries = await Task.WhenAll(saved.Select(game => desktop.Model.ReadLocalVndbArtworkAsync(game.Id, game.VndbId!, desktop.Cancellation)));
            Assert.All(galleries, gallery => Assert.True(File.Exists(gallery.Home)));
            using var bitmap = await visiblePortrait;
            Assert.NotNull(bitmap);
            await desktop.WaitUntilAsync(() => ids.All(id => Directory.Exists(desktop.Games.CharacterPortraitDirectory(id))
                && Directory.GetFiles(desktop.Games.CharacterPortraitDirectory(id), "*.png").Length == 1), "each imported game has its portrait cached");
            Assert.Equal(gameCount, Volatile.Read(ref galleryRequests));
            Assert.Equal(gameCount, Volatile.Read(ref portraitRequests));
            Assert.Equal(2, Volatile.Read(ref throttledGalleryQueries));
        }, reply: async (request, token) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/kana/release")
                return Json("""{"results":[],"more":false}""");
            if (path == "/kana/vn")
            {
                using var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                string id = query.RootElement.GetProperty("filters")[2].GetString()!;
                if (id == "v21" && Interlocked.Increment(ref throttledGalleryQueries) == 1)
                    return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero) }
                    };
                string url = $"https://t.vndb.org/sf/01/{id[1..]}.png";
                return Json($$$$"""{"results":[{"screenshots":[{"url":"{{{{url}}}}","sexual":0,"violence":0,"votecount":1}]}],"more":false}""");
            }

            if (path.StartsWith("/sf/01/", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref galleryRequests) == galleryLimit)
                    firstGalleryRequests.TrySetResult();
            }
            else if (path.StartsWith("/portrait-", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref portraitRequests) == portraitLimit)
                    firstPortraitRequests.TrySetResult();
            }
            else
                throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.");

            await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Landscape) };
        });
    }

    private static GameScanCandidate Candidate(TestDesktop desktop, int index)
    {
        string executable = desktop.CreateFile(Path.Combine($"game-{index}", "start.exe"));
        return new GameScanCandidate($"游戏 {index}", Path.GetDirectoryName(executable)!, executable, null, false, false, false);
    }

    private sealed class CoverScraper(Func<Uri, CancellationToken, Task<byte[]>> download) : IMetadataScraper
    {
        public string Id => "fixture";
        public string Name => "Fixture";

        public Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Cover preparation should not search again.");

        public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken) =>
            download(address, cancellationToken);
    }
}
