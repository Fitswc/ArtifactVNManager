using System.Linq;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Headless")]
public sealed class ViewModelSettingsTests
{
    [Fact]
    public Task DownloadSettingsPersist() => TestDesktop.RunAsync(async desktop =>
    {
        desktop.Model.ImageDownloadConcurrencyInput = 5;
        desktop.Model.VideoDownloadConcurrencyInput = 3;

        await desktop.Model.SaveDownloadSettingsCommand.ExecuteAsync(null);

        var settings = await desktop.Config.ReadSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(5, settings.ImageDownloadConcurrency);
        Assert.Equal(3, settings.VideoDownloadConcurrency);
    });

    [Fact]
    public Task GpuAccelerationTogglePersists() => TestDesktop.RunAsync(async desktop =>
    {
        Assert.True(desktop.Model.GpuAccelerationEnabled);

        await desktop.Model.ToggleGpuAccelerationCommand.ExecuteAsync(null);

        var settings = await desktop.Config.ReadSettingsAsync(TestContext.Current.CancellationToken);
        Assert.False(settings.GpuAccelerationEnabled);
        Assert.False(desktop.Model.GpuAccelerationEnabled);
    });

    [Fact]
    public Task VndbTokenPersists() => TestDesktop.RunAsync(async desktop =>
    {
        desktop.Model.VndbTokenInput = "token-123";

        await desktop.Model.SaveVndbTokenCommand.ExecuteAsync(null);

        var settings = await desktop.Config.ReadSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("token-123", settings.VndbToken);
    });

    [Fact]
    public Task ThemeIsSaved() => TestDesktop.RunAsync(async desktop =>
    {
        var dark = desktop.Model.ThemeOptions.First(option => option.Id == "dark");

        await desktop.Model.SaveThemeCommand.ExecuteAsync(dark);

        var settings = await desktop.Config.ReadSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("dark", settings.Theme);
    });

    [Fact]
    public Task PlayStatusUpdatesLibrary() => TestDesktop.RunAsync(async desktop =>
    {
        string id = await desktop.Model.AddGameAsync(new GameDraft("状态游戏"), null, null);

        await desktop.Model.SetGamePlayStatusAsync(id, "completed");

        var game = Assert.Single(desktop.Model.LibraryGames, candidate => candidate.Game.Id == id);
        Assert.Equal("completed", game.Game.Status);
    });

    [Fact]
    public Task RemovalDropsGameFromLibrary() => TestDesktop.RunAsync(async desktop =>
    {
        string id = await desktop.Model.AddGameAsync(new GameDraft("删除游戏"), null, null);

        await desktop.Model.RemoveGamesAsync([id]);

        Assert.DoesNotContain(desktop.Model.LibraryGames, candidate => candidate.Game.Id == id);
    });

    [Fact]
    public Task DetailsFilterNarrowsDisplayedGames() => TestDesktop.RunAsync(async desktop =>
    {
        string id = await desktop.Model.AddGameAsync(new GameDraft("筛选游戏"), null, null);
        await desktop.Model.SetGamePlayStatusAsync(id, "completed");

        desktop.Model.SetLibraryDetailsFilter("completed", null, null);
        await desktop.Model.RefreshLibraryAsync();

        Assert.Contains(desktop.Model.DisplayedGames, candidate => candidate.Game.Id == id);
        Assert.All(desktop.Model.DisplayedGames, candidate => Assert.Equal("completed", candidate.Game.Status));
    });
}
