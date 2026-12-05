using System.Linq;
using System.Threading.Tasks;
using ArtifactVNManager.ViewModels;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Headless")]
public sealed class ViewModelShellTests
{
    [Fact]
    public Task NotificationsTrackReadState() => TestDesktop.RunAsync(desktop =>
    {
        desktop.Model.Notify("测试通知");

        Assert.True(desktop.Model.HasNotifications);
        Assert.Single(desktop.Model.Notifications);

        desktop.Model.MarkNotificationsRead();

        Assert.False(desktop.Model.HasNotifications);
        return Task.CompletedTask;
    });

    [Fact]
    public Task BackgroundActivityReportsProgressAndEnds() => TestDesktop.RunAsync(desktop =>
    {
        var activity = desktop.Model.BeginBackgroundActivity("测试活动", total: 5);
        Assert.Single(desktop.Model.BackgroundActivities);
        Assert.Equal(5, activity.Maximum);

        activity.AddTotal(3);
        Assert.Equal(8, activity.Maximum);
        Assert.Equal("0 / 8", activity.ProgressText);

        activity.Dispose();
        Assert.Empty(desktop.Model.BackgroundActivities);
        Assert.False(desktop.Model.IsBackgroundActivityRunning);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OpeningAndClosingDetailsRestoresPage() => TestDesktop.RunAsync(async desktop =>
    {
        await desktop.Model.AddGameAsync(new Core.Library.GameDraft("详情游戏"), null, null);
        var card = desktop.Model.LibraryGames.Single();

        await desktop.Model.OpenGameDetailsAsync(card, _ => Task.CompletedTask, _ => Task.CompletedTask);
        Assert.NotNull(desktop.Model.GameDetails);

        desktop.Model.BackFromGameDetailsCommand.Execute(null);
        Assert.Null(desktop.Model.GameDetails);
        Assert.False(desktop.Model.IsHomeShowcase);
    });
}
