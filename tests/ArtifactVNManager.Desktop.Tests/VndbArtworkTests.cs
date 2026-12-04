using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Views;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;
using static ArtifactVNManager.Desktop.Tests.TestArtwork;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class VndbArtworkTests
{
    private const string PortraitPng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII=";
    private const string LandscapeBmp = "Qk1OAAAAAAAAADYAAAAoAAAAAwAAAAIAAAABABgAAAAAABgAAAAAAAAAAAAAAAAAAAAAAAAAAAD/AP8A/wAAAAAAAAD/AP8A/wAAAAAA";

    [Fact]
    public Task HomeReusesTheSameLandscapeAfterGameSwitchAndCacheReopen()
    {
        int requests = 0;
        var finishDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return RunAsync(async desktop =>
        {
            var model = desktop.Model;
            var game = Assert.Single(model.LibraryGames, card => card.Game.VndbId == "v17");
            var other = Assert.Single(model.LibraryGames, card => card != game);
            var home = Assert.Single(desktop.Window.GetVisualDescendants().OfType<HomeView>());
            var hero = Assert.Single(home.GetVisualDescendants().OfType<LocalArtwork>(), image => image.PreviewDecodeWidth > 0);
            model.SelectedGame = game;
            // 主页不再自动下载图库，由搜索保存触发的下载在这里显式模拟。
            var download = model.ReadVndbArtworkAsync(game.Game.Id, "v17", game.Title);
            var ring = Control<ProgressBar>(desktop.Window, "BackgroundActivityRing");
            var status = Control<Button>(desktop.Window, "BackgroundStatusButton");
            var flyout = Assert.IsType<Flyout>(status.Flyout);
            var content = Assert.IsType<Control>(flyout.Content, exactMatch: false);
            try
            {
                await desktop.WaitUntilAsync(() => Volatile.Read(ref requests) >= 3 && ring.IsIndeterminate,
                    "the task ring is active during the image download");
                Click(status);
                await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<ProgressBar>()
                        .Any(bar => bar.IsEffectivelyVisible && AutomationProperties.GetName(bar) == "正在下载 VNDB 游戏 图片"),
                    "the VNDB download appears in the task flyout");
            }
            finally
            {
                flyout.Hide();
                finishDownload.TrySetResult();
            }
            await desktop.WaitUntilAsync(() => hero.Source is Bitmap && hero.FilePath == model.HomeArtworkPath,
                "the selected game's downloaded landscape is displayed on home");
            await download;
            Assert.False(ring.IsIndeterminate);

            string path = Assert.IsType<string>(hero.FilePath);
            string folder = desktop.Games.VndbArtworkDirectory(game.Game.Id, "v17");
            Assert.Equal(folder, Path.GetDirectoryName(path));
            Assert.StartsWith("landscape-", Path.GetFileName(path));
            string[] stored = Directory.GetFiles(folder, "landscape-*.png");
            Assert.Equal(2, stored.Length);
            Assert.All(stored, AssertPng);

            var cachedRead = model.ReadVndbArtworkAsync(game.Game.Id, "v17", game.Title);
            Assert.Empty(model.BackgroundActivities);
            Assert.Equal(path, (await cachedRead).Home);

            model.SelectedGame = other;
            Assert.Null(model.HomeArtworkPath);
            model.SelectedGame = game;
            await desktop.WaitUntilAsync(() => hero.FilePath == path && hero.Source is Bitmap, "home restores the fixed background");

            using var offline = CreateHttpClient((request, _) =>
                throw new InvalidOperationException($"The completed gallery should not request {request.RequestUri}."));
            var reopened = new VndbArtworkStore(desktop.Games, new VndbScraper(new VndbClient(offline)));
            var cached = await reopened.GetAsync(game.Game.Id, "v17", desktop.Cancellation);
            Assert.Equal(path, cached.Home);
            Assert.Equal(2, cached.Images.Length);
            Assert.Equal(4, Volatile.Read(ref requests));
        }, seed: desktop =>
        {
            AddVndbGame(desktop);
            desktop.Games.Add(new GameDraft("本地记录"));
        }, reply: async (request, token) =>
        {
            Interlocked.Increment(ref requests);
            if (request.RequestUri?.AbsolutePath == "/sf/01/1.png")
                await finishDownload.Task.WaitAsync(token);
            return request.RequestUri?.AbsolutePath switch
            {
                "/kana/vn" => Json("""
                                   {"results":[{"screenshots":[
                                     {"url":"https://t.vndb.org/sf/01/1.png","sexual":0,"violence":0,"votecount":1},
                                     {"url":"https://t.vndb.org/sf/01/2.png","sexual":0,"violence":0,"votecount":1}
                                   ]}],"more":false}
                                   """),
                "/kana/release" => Json("""{"results":[],"more":false}"""),
                "/sf/01/1.png" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Convert.FromBase64String(LandscapeBmp))
                },
                "/sf/01/2.png" => Png(LandscapePng),
                _ => throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.")
            };
        });
    }

    [Fact]
    public Task LibraryAndDetailsUseTheSavedScraperCover() =>
        RunAsync(async desktop =>
        {
            var model = desktop.Model;
            await desktop.OpenLibraryAsync();
            model.ShowNonLocalGames = true;
            var card = Assert.Single(model.DisplayedGames);
            var artwork = await model.ReadVndbArtworkAsync(card.Game.Id, "v17", card.Title);
            Assert.StartsWith("artwork-", Path.GetFileName(Assert.Single(artwork.Images)));

            await model.RefreshLibraryAsync();
            card = Assert.Single(model.DisplayedGames);
            string savedCover = Assert.IsType<string>(card.CoverPath);
            var library = Control<ListBox>(desktop.Window, "LibraryGrid");
            await desktop.WaitUntilAsync(() => library.GetVisualDescendants().OfType<LocalArtwork>()
                .Any(image => image.FilePath == savedCover && image.Source is Bitmap), "library renders the saved cover");

            await model.OpenGameDetailsAsync(card, _ => Task.CompletedTask, _ => Task.CompletedTask);
            var host = Control<ContentControl>(desktop.Window, "PageContentHost");
            GameDetailsView? details = null;
            await desktop.WaitUntilAsync(() => (details = host.GetVisualDescendants().OfType<GameDetailsView>()
                .SingleOrDefault()) is not null, "details page is displayed");
            var detailCover = Control<LocalArtwork>(details!, "DetailPoster");
            await desktop.WaitUntilAsync(() => detailCover.FilePath == savedCover && detailCover.Source is Bitmap,
                "details renders the same saved cover");
        }, seed: desktop => desktop.Games.AddScrapedGame(new GameDraft("VNDB 游戏"),
            new ScrapedGame("vndb", "v17", "VNDB 游戏"), Convert.FromBase64String(LandscapePng)),
            reply: (request, _) => Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/kana/vn" => Json("""
                                   {"results":[{"image":{"url":"https://t.vndb.org/cv/01/1.png","sexual":0,"violence":0,"votecount":1},
                                   "screenshots":[{"url":"https://t.vndb.org/sf/01/1.png","sexual":0,"violence":0,"votecount":1}]}],"more":false}
                                   """),
                "/kana/release" => Json("""
                                        {"results":[{"images":[{"url":"https://t.vndb.org/cv/01/2.png","type":"pkgfront","sexual":0,"violence":0,"votecount":1}]}],"more":false}
                                        """),
                "/cv/01/1.png" => Png(LandscapePng),
                "/cv/01/2.png" or "/sf/01/1.png" => Png(PortraitPng),
                _ => throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.")
            }));

    [Fact]
    public Task DetailsUsesOnlyLandscapeArtworkWhenGalleryAlsoHasPortraitAndSquareImages()
    {
        int downloads = 0;
        return RunAsync(async desktop =>
        {
            var model = desktop.Model;
            var game = Assert.Single(model.LibraryGames);
            await desktop.OpenLibraryAsync();
            // 详情页不再自动补图：先手动下载图库，再验证背景只挑横图。
            await model.ReadVndbArtworkAsync(game.Game.Id, "v17", game.Title);
            await model.OpenGameDetailsAsync(game, _ => Task.CompletedTask, _ => Task.CompletedTask);
            var host = Control<ContentControl>(desktop.Window, "PageContentHost");
            GameDetailsView? page = null;
            await desktop.WaitUntilAsync(() => (page = host.GetVisualDescendants().OfType<GameDetailsView>().SingleOrDefault()) is not null,
                "details page is displayed");
            var backdrop = Control<Image>(Assert.IsType<GameDetailsView>(page), "DetailBackdrop");
            await desktop.WaitUntilAsync(() => backdrop.Source is Bitmap { PixelSize: var size } && size.Width > size.Height,
                "details displays the landscape from the mixed-orientation gallery");

            var artwork = await model.ReadVndbArtworkAsync(game.Game.Id, "v17", game.Title);
            Assert.Equal(3, artwork.Images.Length);
            Assert.Equal(Convert.FromBase64String(LandscapePng), File.ReadAllBytes(Assert.IsType<string>(artwork.Home)));
            foreach (string path in artwork.Images.Where(path => path != artwork.Home))
                Assert.Null(LocalArtwork.Decode(path, 1600, landscapeOnly: true));
            Assert.Equal(3, Volatile.Read(ref downloads));
        }, seed: AddVndbGame, reply: (request, _) =>
        {
            if (request.RequestUri?.AbsolutePath is "/sf/01/1.png" or "/sf/01/2.png" or "/sf/01/3.png")
            {
                Interlocked.Increment(ref downloads);
                return Task.FromResult(Png(request.RequestUri.AbsolutePath switch
                {
                    "/sf/01/1.png" => PortraitPng,
                    "/sf/01/2.png" => LandscapePng,
                    _ => "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGOonLQWiBggFAAvXgbhxsXcCAAAAABJRU5ErkJggg=="
                }));
            }

            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/kana/vn" => Json("""
                                   {"results":[{"screenshots":[
                                     {"url":"https://t.vndb.org/sf/01/1.png","sexual":0,"violence":0,"votecount":1},
                                     {"url":"https://t.vndb.org/sf/01/2.png","sexual":0,"violence":0,"votecount":1},
                                     {"url":"https://t.vndb.org/sf/01/3.png","sexual":0,"violence":0,"votecount":1}
                                   ]}],"more":false}
                                   """),
                "/kana/release" => Json("""{"results":[],"more":false}"""),
                _ => throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.")
            });
        });
    }

    [Fact]
    public Task DetailsUsesAnOfflineCachedBackdropInsteadOfTheLegacyCover() => RunAsync(async desktop =>
    {
        var model = desktop.Model;
        var game = Assert.Single(model.LibraryGames);
        await desktop.OpenLibraryAsync();
        await model.OpenGameDetailsAsync(game, _ => Task.CompletedTask, _ => Task.CompletedTask);
        var host = Control<ContentControl>(desktop.Window, "PageContentHost");
        GameDetailsView? page = null;
        await desktop.WaitUntilAsync(() => (page = host.GetVisualDescendants().OfType<GameDetailsView>().SingleOrDefault()) is not null,
            "details page is displayed");
        var backdrop = Control<Image>(Assert.IsType<GameDetailsView>(page), "DetailBackdrop");
        var local = await model.ReadLocalVndbArtworkAsync(game.Game.Id, "v17", desktop.Cancellation);
        Assert.Equal("landscape-backdrop.png", Path.GetFileName(Assert.Single(local.Images)));
        await desktop.WaitUntilAsync(() => backdrop.Source is Bitmap { PixelSize: var size } && size.Width > size.Height,
            "details displays the cached landscape and excludes the legacy cover");
    }, seed: desktop =>
    {
        var cover = new Uri("https://t.vndb.org/cv/01/1.png");
        string id = desktop.Games.Add(new GameDraft("VNDB 游戏"),
            new VndbGame("v17", "VNDB 游戏", null, null, null, null, null, null, CoverOriginal: cover));
        string folder = Directory.CreateDirectory(desktop.Games.VndbArtworkDirectory(id, "v17")).FullName;
        string oldCoverKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cover.AbsoluteUri)));
        File.WriteAllBytes(Path.Combine(folder, $"artwork-{oldCoverKey}.png"), Convert.FromBase64String(PortraitPng));
        File.WriteAllBytes(Path.Combine(folder, "landscape-backdrop.png"), Convert.FromBase64String(LandscapePng));
        File.WriteAllText(Path.Combine(folder, VndbArtworkStore.CompleteMarker), "");
    });

    [Theory]
    [InlineData("add", false)]
    [InlineData("update", false)]
    [InlineData("batch", false)]
    [InlineData("add", true)]
    public Task SavingMetadataStartsIndependentArtworkDownloadsBeforeOpeningTheCard(string operation, bool cancelPortraits)
    {
        var imageRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var portraitRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishPortrait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var portrait = new Uri("https://cdn.ymgal.games/character.png");
        int imageRequests = 0;
        int portraitRequests = 0;
        return RunAsync(async desktop =>
        {
            var model = desktop.Model;
            var draft = new GameDraft("VNDB 游戏");
            var metadata = new ScrapedGame("vndb", "v17", "Original VNDB title", ChineseTitle: "作品中文名",
                Details: new ScrapedGameDetails(Characters: [new GameCharacter("主角", null, Image: portrait), new GameCharacter("配角", null, Image: portrait)]));
            byte[] cover = Convert.FromBase64String(LandscapeBmp);
            string id;
            Task<LocalVndbArtwork> artworkRead;
            try
            {
                switch (operation)
                {
                    case "update":
                        id = await model.AddGameAsync(draft, null, null);
                        await model.ApplyScrapedMetadataAsync(id, metadata, cover);
                        break;
                    case "batch":
                        var candidate = desktop.CreateScanCandidate(draft.Title, Path.Combine("game", "start.exe"));
                        id = Assert.Single(await model.ImportScannedGamesAsync([new ScannedGameImport(candidate, metadata, cover)]));
                        Assert.Empty(await model.ImportScannedGamesAsync([new ScannedGameImport(candidate, metadata with { Id = "v99" })]));
                        break;
                    default:
                        id = await model.AddGameAsync(draft, metadata, cover);
                        break;
                }

                Assert.Null(model.SelectedGame);
                Assert.Null(model.GameDetails);
                var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
                Assert.Equal("v17", saved.VndbId);
                Assert.Equal(operation == "add" ? draft.Title : metadata.ChineseTitle, saved.Title);
                string coverPath = Assert.IsType<string>(saved.CoverPath);
                Assert.Equal("cover.bmp", Path.GetFileName(coverPath));
                Assert.Equal(cover, File.ReadAllBytes(coverPath));
                await imageRequested.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                await portraitRequested.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                artworkRead = model.ReadVndbArtworkAsync(id, "v17", saved.Title);
                // Artwork and portraits share one notification row per game.
                var images = Assert.Single(model.BackgroundActivities,
                    activity => activity.Title == $"正在下载 {saved.Title} 图片");
                Assert.Equal(0, images.Completed);
                // Portrait and artwork downloads now share one row, so finishing the portraits no
                // longer ends a separate task; the row stays until the gallery also completes.
                finishPortrait.TrySetResult();
                string portraitFolder = desktop.Games.CharacterPortraitDirectory(id);
                await desktop.WaitUntilAsync(() => Directory.Exists(portraitFolder)
                    && Directory.GetFiles(portraitFolder, "*.png").Length == 1, "portrait cached");
                Assert.Contains(images, model.BackgroundActivities);
                AssertPng(Assert.Single(Directory.GetFiles(portraitFolder, "*.png")));
                Assert.Equal(1, Volatile.Read(ref portraitRequests));
            }
            finally
            {
                finishPortrait.TrySetResult();
                finishDownload.TrySetResult();
            }

            var artwork = await artworkRead;
            Assert.True(File.Exists(artwork.Home));
            Assert.Equal(1, Volatile.Read(ref imageRequests));
        }, reply: async (request, token) =>
        {
            switch (request.RequestUri?.AbsolutePath)
            {
                case "/kana/vn":
                    return Json("""
                                {"results":[{"screenshots":[
                                  {"url":"https://t.vndb.org/sf/01/1.png","sexual":0,"violence":0,"votecount":1}
                                ]}],"more":false}
                                """);
                case "/kana/release":
                    return Json("""{"results":[],"more":false}""");
                case "/sf/01/1.png":
                    Interlocked.Increment(ref imageRequests);
                    imageRequested.TrySetResult();
                    await finishDownload.Task.WaitAsync(token);
                    return Png(LandscapePng);
                case "/character.png":
                    Assert.Equal(portrait, request.RequestUri);
                    Interlocked.Increment(ref portraitRequests);
                    portraitRequested.TrySetResult();
                    await finishPortrait.Task.WaitAsync(token);
                    return Png(PortraitPng);
                default:
                    throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.");
            }
        });
    }

    [Fact]
    public Task RemovingAGameWhileArtworkDownloadsDoesNotRecreateItsDataDirectory()
    {
        var imageRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var imageCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var portraitRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var portraitCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var portrait = new Uri("https://cdn.ymgal.games/removal-portrait.png");
        return RunAsync(async desktop =>
        {
            var game = Assert.Single(desktop.Model.LibraryGames);
            string id = game.Game.Id;
            var download = desktop.Model.ReadVndbArtworkAsync(id, "v17", game.Title);
            Task removal;
            try
            {
                await Task.WhenAll(imageRequested.Task, portraitRequested.Task).WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                removal = desktop.Model.RemoveGamesAsync([id]);
                await Task.WhenAll(imageCancelled.Task, portraitCancelled.Task).WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
                Assert.False(removal.IsCompleted);
                Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
            }
            finally
            {
                finishDownload.TrySetResult();
            }

            await removal.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
            Assert.Empty((await download).Images);
            Assert.Empty(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
            Assert.False(Directory.Exists(Path.GetDirectoryName(desktop.Games.VndbArtworkDirectory(id, "v17"))));
        }, seed: desktop => desktop.Games.AddScrapedGame(new GameDraft("VNDB 游戏"),
            new ScrapedGame("vndb", "v17", "VNDB 游戏", Details: new ScrapedGameDetails(
                Characters: [new GameCharacter("角色", null, Image: portrait)]))), reply: async (request, token) =>
        {
            switch (request.RequestUri?.AbsolutePath)
            {
                case "/kana/vn":
                    return Json("""
                                {"results":[{"screenshots":[
                                  {"url":"https://t.vndb.org/sf/01/1.png","sexual":0,"violence":0,"votecount":1}
                                ]}],"more":false}
                                """);
                case "/kana/release":
                    return Json("""{"results":[],"more":false}""");
                case "/sf/01/1.png":
                    imageRequested.TrySetResult();
                    await WaitForCancellationAsync(imageCancelled, token);
                    throw new InvalidOperationException("The artwork download must be cancelled.");
                case "/removal-portrait.png":
                    portraitRequested.TrySetResult();
                    await WaitForCancellationAsync(portraitCancelled, token);
                    throw new InvalidOperationException("The portrait download must be cancelled.");
                default:
                    throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.");
            }
        });

        async Task WaitForCancellationAsync(TaskCompletionSource cancelled, CancellationToken token)
        {
            try
            {
                await finishDownload.Task.WaitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled.TrySetResult();
                await finishDownload.Task;
                throw;
            }
        }
    }

    private static void AddVndbGame(TestDesktop desktop) => desktop.Games.Add(new GameDraft("VNDB 游戏"),
        new VndbGame("v17", "VNDB 游戏", null, null, null, null, null, null));

    private static HttpResponseMessage Png(string base64) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(Convert.FromBase64String(base64))
    };
}
