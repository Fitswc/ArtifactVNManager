using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Library;
using GalManager.ViewModels;
using Xunit;
using static GalManager.Desktop.Tests.TestDesktop;

namespace GalManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class PortraitCacheTests
{
    [Fact]
    public Task CachesPortraitByUrlHashAndLoadsItFromDiskWithAColdMemoryCache()
    {
        var address = new Uri("https://cdn.ymgal.games/character.png?revision=2");
        byte[] image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII=");
        int downloads = 0;

        return RunAsync(async desktop =>
        {
            string id = Assert.Single(desktop.Model.LibraryGames).Game.Id;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(desktop.Cancellation);
            using var first = await desktop.Model.LoadCharacterPortraitAsync(id, address, 0, cancellation);
            Assert.NotNull(first);
            Assert.Equal(1, downloads);

            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)));
            string cache = Path.Combine(desktop.Databases.Paths.RootDirectory, "games", id, "cache", "portraits");
            string file = Assert.Single(Directory.GetFiles(cache));
            Assert.Equal(hash[..32] + ".img", Path.GetFileName(file));
            Assert.Equal(image, File.ReadAllBytes(file));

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
    public Task MissingUrlYieldsNullLoader() => RunAsync(desktop =>
    {
        string id = Assert.Single(desktop.Model.LibraryGames).Game.Id;
        var character = new CharacterCard(new GameCharacter("角色", null), desktop.Model, id);

        Assert.Null(character.PortraitLoader);
        return Task.CompletedTask;
    }, seed: desktop => desktop.Games.Add(new GameDraft("角色肖像测试")));
}
