using System.Threading.Tasks;
using Avalonia.Headless;
using ArtifactVNManager.Views;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Headless")]
public sealed class HeadlessViewTests
{
    [Fact]
    public async Task CoreViewsLoadFromXaml()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));

        await session.Dispatch(() =>
        {
            _ = new HomeView();
            _ = new GameDetailsView();
            _ = new SettingsView();
        }, TestContext.Current.CancellationToken);
    }
}
