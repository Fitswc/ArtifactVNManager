using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.Views;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class PageTransitionTests
{
    [Fact]
    public Task SwitchingBetweenPagesInTheSameHostRestartsTheFade() => RunAsync(async desktop =>
    {
        var model = desktop.Model;
        var content = Control<ContentControl>(desktop.Window, "PageContentHost");
        var home = Assert.Single(content.GetVisualDescendants().OfType<HomeView>());
        Assert.Empty(content.GetVisualDescendants().OfType<LibraryView>());
        Assert.Empty(content.GetVisualDescendants().OfType<SettingsView>());
        bool pageFaded = false;
        content.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.OpacityProperty && content.Opacity < 1)
                pageFaded = true;
        };

        bool animationsEnabled = MainWindow.PageAnimationsEnabled();
        model.OpenLibraryCommand.Execute(null);
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<LibraryView>().Any(), "library attached");
        var library = Assert.Single(content.GetVisualDescendants().OfType<LibraryView>());
        if (animationsEnabled)
            await desktop.WaitUntilAsync(() => pageFaded && content.Opacity > 0.999, "library entrance completed");

        pageFaded = false;
        model.OpenSettingsCommand.Execute(null);
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<SettingsView>().Any(), "settings attached");
        if (animationsEnabled)
            await desktop.WaitUntilAsync(() => pageFaded, "settings animated in the same host");
        else
            await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal(animationsEnabled, pageFaded);

        pageFaded = false;
        model.SelectedPage = model.Pages.Single(page => page.Id == "home");
        if (animationsEnabled)
            await desktop.WaitUntilAsync(() => pageFaded && content.Opacity > 0.999, "home animation completed after interrupting settings");
        else
            await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Same(home, Assert.Single(content.GetVisualDescendants().OfType<HomeView>()));
        Assert.False(library.IsAttachedToVisualTree());

        model.OpenLibraryCommand.Execute(null);
        await desktop.WaitUntilAsync(library.IsAttachedToVisualTree, "existing library returned");
        Assert.Same(library, Assert.Single(content.GetVisualDescendants().OfType<LibraryView>()));

        var stats = model.Pages.Single(page => page.Id == "stats");
        model.SelectedNavigation = stats;
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.IsEffectivelyVisible && text.Text == stats.Message), "statistics in the page host");
        Assert.False(library.IsAttachedToVisualTree());
    });
}
