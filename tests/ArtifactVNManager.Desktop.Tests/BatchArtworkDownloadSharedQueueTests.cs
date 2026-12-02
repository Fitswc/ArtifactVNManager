using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class BatchArtworkDownloadSharedQueueTests
{
    private static readonly byte[] Landscape =
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAASCAIAAAC1qksFAAAAH0lEQVR4nGOonLSWpohh1IJRC0YtGLVg1IJRC+hhAQBlot4ukkyfFAAAAABJRU5ErkJggg==");

    [Fact]
    public Task GalleryAndPortraitDownloadsShareOneQueue()
    {
        const int gameCount = 4;
        const int limit = 2;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedLimit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0;
        int peak = 0;
        int galleryRequests = 0;
        int portraitRequests = 0;

        return RunAsync(async desktop =>
        {
            desktop.Model.ImageDownloadConcurrencyInput = limit;
            await desktop.Model.SaveDownloadSettingsCommand.ExecuteAsync(null);
            var settings = await desktop.Config.ReadSettingsAsync(desktop.Cancellation);
            Assert.Equal(limit, settings.ImageDownloadConcurrency);
            // The old portrait knob mirrors the single shared limit now.
            Assert.Equal(limit, settings.PortraitDownloadConcurrency);

            var batch = Enumerable.Range(0, gameCount).Select(index =>
            {
                string executable = desktop.CreateFile(Path.Combine($"game-{index}", "start.exe"));
                var candidate = new GameScanCandidate($"游戏 {index}", Path.GetDirectoryName(executable)!,
                    executable, null, false, false, false);
                var character = new GameCharacter("主角", null,
                    Image: new Uri($"https://cdn.ymgal.games/portrait-{index}.png"));
                var metadata = new ScrapedGame("vndb", $"v{17 + index}", candidate.Title,
                    Details: new ScrapedGameDetails(Characters: [character]));
                return new ScannedGameImport(candidate, metadata);
            }).ToArray();

            var ids = await desktop.Model.ImportScannedGamesAsync(batch);
            Assert.Equal(batch.Length, ids.Count);

            try
            {
                await reachedLimit.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.True(Volatile.Read(ref peak) <= limit,
                    $"peak concurrency {peak} exceeded the shared limit {limit}");
            }
            finally
            {
                release.TrySetResult();
            }

            var saved = desktop.Databases.ReadLibraryGames(desktop.Cancellation);
            await desktop.WaitUntilAsync(() => saved.All(game => File.Exists(Path.Combine(
                desktop.Games.VndbArtworkDirectory(game.Id, game.VndbId!), VndbArtworkStore.CompleteMarker))), "all batch galleries cached");
            await desktop.WaitUntilAsync(() => ids.All(id => Directory.Exists(desktop.Games.CharacterPortraitDirectory(id))
                && Directory.GetFiles(desktop.Games.CharacterPortraitDirectory(id), "*.png").Length == 1), "each imported game has its portrait cached");

            Assert.Equal(gameCount, Volatile.Read(ref galleryRequests));
            Assert.Equal(gameCount, Volatile.Read(ref portraitRequests));
            Assert.Equal(limit, Volatile.Read(ref peak));
        }, reply: async (request, token) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/kana/release")
                return Json("""{"results":[],"more":false}""");
            if (path == "/kana/vn")
            {
                using var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                string id = query.RootElement.GetProperty("filters")[2].GetString()!;
                string url = $"https://t.vndb.org/sf/01/{id[1..]}.png";
                return Json($$$$"""{"results":[{"screenshots":[{"url":"{{{{url}}}}","sexual":0,"violence":0,"votecount":1}]}],"more":false}""");
            }

            if (path.StartsWith("/sf/01/", StringComparison.Ordinal))
                Interlocked.Increment(ref galleryRequests);
            else if (path.StartsWith("/portrait-", StringComparison.Ordinal))
                Interlocked.Increment(ref portraitRequests);
            else
                throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.");

            int current = Interlocked.Increment(ref active);
            NotePeak(current);
            if (current >= limit)
                reachedLimit.TrySetResult();

            try
            {
                await release.Task.WaitAsync(token);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Landscape) };
        });

        void NotePeak(int value)
        {
            int seen;
            while (value > (seen = Volatile.Read(ref peak))
                   && Interlocked.CompareExchange(ref peak, value, seen) != seen)
            {
            }
        }
    }
}
