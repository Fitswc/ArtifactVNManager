using System.Linq;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Headless")]
public sealed class ViewModelTests
{
    [Fact]
    public Task InitializeSetsReadyAndPages() => TestDesktop.RunAsync(desktop =>
    {
        Assert.True(desktop.Model.IsReady);
        Assert.True(desktop.Model.Pages.Count >= 3);
        Assert.NotNull(desktop.Model.SelectedPage);
        return Task.CompletedTask;
    });

    [Fact]
    public Task LibraryFilterFollowsSearchText() => TestDesktop.RunAsync(async desktop =>
    {
        Assert.Equal(2, desktop.Model.LibraryGames.Count);

        desktop.Model.SearchText = "不存在的标题";
        await Task.Yield();
        Assert.Empty(desktop.Model.DisplayedGames);

        desktop.Model.SearchText = "";
        await Task.Yield();
        Assert.Equal(2, desktop.Model.DisplayedGames.Count);
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("第一款"));
        desktop.Games.Add(new GameDraft("第二款"));
    });

    [Fact]
    public Task ToggleHomeOpeningVideoPersists() => TestDesktop.RunAsync(async desktop =>
    {
        await desktop.Model.ToggleHomeOpeningVideoCommand.ExecuteAsync(null);

        var settings = await desktop.Config.ReadSettingsAsync(TestContext.Current.CancellationToken);
        Assert.False(settings.HomeOpeningVideoEnabled);
        Assert.False(desktop.Model.HomeOpeningVideoEnabled);
    });

    [Fact]
    public Task SelectingPageChangesCurrentPage() => TestDesktop.RunAsync(desktop =>
    {
        var library = desktop.Model.Pages.First(page => page.Title == "游戏库");

        desktop.Model.SelectedPage = library;

        Assert.Same(library, desktop.Model.SelectedPage);
        Assert.NotNull(desktop.Model.CurrentPage);
        return Task.CompletedTask;
    });
}
