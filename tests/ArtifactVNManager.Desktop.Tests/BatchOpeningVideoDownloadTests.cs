using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class BatchOpeningVideoDownloadTests
{
    [Fact]
    public Task BatchOpeningVideosQueueBeyondTheLimitAndEachSavesToItsGame()
    {
        const int gameCount = 4;
        var started = CreateSignals();
        var release = CreateSignals();

        return RunAsync(async desktop =>
        {
            Assert.Equal(2, desktop.Model.VideoDownloadConcurrencyInput);
            desktop.Model.VideoDownloadConcurrencyInput = 4;
            await desktop.Model.SaveDownloadSettingsCommand.ExecuteAsync(null);
            var settings = await desktop.Config.ReadSettingsAsync(desktop.Cancellation);
            Assert.Equal(2, settings.VideoDownloadConcurrency);

            var candidates = Enumerable.Range(0, gameCount).Select(desktop.CreateBatchCandidate).ToArray();
            var choices = Enumerable.Range(0, gameCount).ToDictionary(index => candidates[index].ExecutablePath, index =>
                new OpeningVideoChoice(new ScrapedGame("local", "", candidates[index].Title), Steam:
                    new SteamStoreClient.SteamTrailer(new Uri($"https://cdn.steam.example/video/{index}"), ".webm")),
                LocalGameScanner.PathComparer);
            var ids = await desktop.Model.ImportScannedGamesAsync(
                [.. candidates.Select(candidate => new ScannedGameImport(candidate))], choices);
            Assert.Equal(gameCount, ids.Count);

            try
            {
                await Task.WhenAll(started[0].Task, started[1].Task).WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.False(started[2].Task.IsCompleted);
                Assert.False(started[3].Task.IsCompleted);
                var queued = desktop.Model.BackgroundActivities
                    .Where(activity => activity.Title.StartsWith("排队中 · 片头视频", StringComparison.Ordinal)).ToArray();
                Assert.Equal(2, queued.Length);
                Assert.All(queued, activity => Assert.True(activity.IsIndeterminate));

                release[0].TrySetResult();
                await started[2].Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.False(started[3].Task.IsCompleted);
            }
            finally
            {
                foreach (var signal in release)
                    signal.TrySetResult();
            }

            await desktop.WaitUntilAsync(() => ids.All(id => desktop.Games.FindOpeningVideo(id) is not null),
                "all queued opening videos saved");
            var saved = desktop.Databases.ReadLibraryGames(desktop.Cancellation);
            for (int index = 0; index < gameCount; index++)
            {
                var game = Assert.Single(saved, game => game.ExecutablePath == candidates[index].ExecutablePath);
                string video = Assert.IsType<string>(desktop.Games.FindOpeningVideo(game.Id));
                Assert.Equal([(byte)index], await File.ReadAllBytesAsync(video, desktop.Cancellation));
            }
        }, reply: async (request, token) =>
        {
            int index = int.Parse(request.RequestUri!.Segments[^1], CultureInfo.InvariantCulture);
            started[index].TrySetResult();
            await release[index].Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([(byte)index]) };
        });

        static TaskCompletionSource[] CreateSignals() =>
            [.. Enumerable.Range(0, gameCount).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))];
    }

    [Fact]
    public Task BatchRemovalWaitsForActiveVideoAndCancelsQueuedVideo()
    {
        var activeRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishActive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishOther = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queuedRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        return RunAsync(async desktop =>
        {
            var candidates = Enumerable.Range(0, 3).Select(desktop.CreateBatchCandidate).ToArray();
            var choices = Enumerable.Range(0, 3).ToDictionary(index => candidates[index].ExecutablePath, index => new OpeningVideoChoice(
                new ScrapedGame("local", "", candidates[index].Title), Steam:
                new SteamStoreClient.SteamTrailer(new Uri($"https://cdn.steam.example/video/{index}"), ".webm")));
            var ids = await desktop.Model.ImportScannedGamesAsync(
                [.. candidates.Select(candidate => new ScannedGameImport(candidate))], choices);

            try
            {
                await Task.WhenAll(activeRequested.Task, otherRequested.Task).WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                var removal = desktop.Model.RemoveGamesAsync([ids[0], ids[2]]);
                await activeCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.False(removal.IsCompleted);
                Assert.Equal(3, desktop.Databases.ReadLibraryGames(desktop.Cancellation).Count);

                finishActive.TrySetResult();
                await removal.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.Equal(ids[1], Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation)).Id);
                Assert.False(queuedRequested.Task.IsCompleted);
            }
            finally
            {
                finishActive.TrySetResult();
                finishOther.TrySetResult();
            }

            await desktop.WaitUntilAsync(() => desktop.Games.FindOpeningVideo(ids[1]) is not null,
                "the retained game's video still downloads");
            Assert.False(queuedRequested.Task.IsCompleted);
        }, reply: async (request, token) =>
        {
            switch (request.RequestUri?.Segments[^1])
            {
                case "0":
                    activeRequested.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        activeCancelled.TrySetResult();
                        await finishActive.Task;
                        throw;
                    }
                    break;
                case "1":
                    otherRequested.TrySetResult();
                    await finishOther.Task.WaitAsync(token);
                    break;
                default:
                    queuedRequested.TrySetResult();
                    break;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
        });
    }
}
