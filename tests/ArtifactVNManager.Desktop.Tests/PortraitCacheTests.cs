using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class PortraitCacheTests
{
    private const string PortraitBmp = "Qk1OAAAAAAAAADYAAAAoAAAAAgAAAAMAAAABABgAAAAAABgAAAAAAAAAAAAAAAAAAAAAAAAAAAD/AP8AAAAAAP8A/wAAAAAA/wD/AAAA";

    [Fact]
    public Task CachesPortraitAsPngAndLoadsItFromDiskWithAColdMemoryCache()
    {
        var address = new Uri("https://cdn.ymgal.games/character.bmp?revision=2");
        byte[] image = Convert.FromBase64String(PortraitBmp);
        int downloads = 0;

        return RunAsync(async desktop =>
        {
            string id = Assert.Single(desktop.Model.LibraryGames).Game.Id;
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)))[..32];
            string cache = Path.Combine(desktop.Databases.Paths.RootDirectory, "games", id, "cache", "portraits");
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(desktop.Cancellation);
            using var first = await desktop.Model.LoadCharacterPortraitAsync(id, address, 0, cancellation);
            Assert.NotNull(first);
            Assert.Equal(new Avalonia.PixelSize(2, 3), first.PixelSize);
            Assert.Equal(1, downloads);

            string file = Assert.Single(Directory.GetFiles(cache));
            Assert.Equal(hash + ".png", Path.GetFileName(file));
            Assert.Equal("89504E470D0A1A0A", Convert.ToHexString(File.ReadAllBytes(file).AsSpan(0, 8)));

            var coldModel = desktop.CreateIndependentModel();
            using var second = await coldModel.LoadCharacterPortraitAsync(id, address, 0, cancellation);
            Assert.NotNull(second);
            Assert.Equal(first.PixelSize, second.PixelSize);
            Assert.Equal(1, downloads);
        }, seed: desktop => desktop.Games.Add(new GameDraft("角色肖像测试")), reply: (request, _) =>
        {
            Assert.Equal(address, request.RequestUri);
            Interlocked.Increment(ref downloads);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
        });
    }

    [Fact]
    public Task SavingCharactersWithoutVndbStillDownloadsTheirPortraits()
    {
        var address = new Uri("https://cdn.ymgal.games/character.bmp");
        return RunAsync(async desktop =>
        {
            var metadata = new ScrapedGame("ymgal", "123", "角色肖像测试",
                Details: new ScrapedGameDetails(Characters: [new GameCharacter("角色", null, Image: address)]));
            string id = await desktop.Model.AddGameAsync(new GameDraft(metadata.Title), metadata, null);
            string folder = desktop.Games.CharacterPortraitDirectory(id);

            await desktop.WaitUntilAsync(() => Directory.Exists(folder) && Directory.GetFiles(folder, "*.png").Length == 1,
                "portrait download without VNDB metadata");
            Assert.Null(desktop.Model.SelectedGame);
            Assert.Null(Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation)).VndbId);
        }, reply: (request, _) =>
        {
            Assert.Equal(address, request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(PortraitBmp))
            });
        });
    }

    [Fact]
    public Task MissingUrlYieldsNullLoader() => RunAsync(desktop =>
    {
        string id = Assert.Single(desktop.Model.LibraryGames).Game.Id;
        var character = new CharacterCard(new GameCharacter("角色", null), desktop.Model, id);

        Assert.Null(character.PortraitLoader);
        return Task.CompletedTask;
    }, seed: desktop => desktop.Games.Add(new GameDraft("角色肖像测试")));
}
