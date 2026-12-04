using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

internal sealed class TestDesktop : IAsyncDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArtifactVNManager-DesktopTests-");
    private readonly CancellationTokenSource _shutdown;
    private readonly HttpClient _http;
    private readonly ServiceProvider _services;

    internal TestDesktop(CancellationToken cancellationToken,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? reply)
    {
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _http = CreateHttpClient(reply);
        _services = new ServiceCollection()
            .AddArtifactVNManagerInfrastructure(new AppDataPaths(_directory.FullName))
            .AddSingleton(new VndbClient(_http))
            .AddSingleton(new SteamStoreClient(_http))
            .AddSingleton(new BangumiScraper(_http))
            .AddSingleton(new YmgalScraper(_http))
            .AddSingleton(provider => new ScraperManager(provider.GetRequiredService<JsonConfigStore>(),
                provider.GetRequiredService<VndbScraper>(), provider.GetRequiredService<BangumiScraper>(),
                provider.GetRequiredService<YmgalScraper>(), _http))
            .AddSingleton<MainViewModel>()
            .BuildServiceProvider();
        Window = new MainWindow { DataContext = Model };
    }

    internal MainWindow Window { get; }
    internal MainViewModel Model => _services.GetRequiredService<MainViewModel>();
    internal MainViewModel CreateIndependentModel() => ActivatorUtilities.CreateInstance<MainViewModel>(_services);
    internal GameRepository Games => _services.GetRequiredService<GameRepository>();
    internal LocalDatabases Databases => _services.GetRequiredService<LocalDatabases>();
    internal JsonConfigStore Config => _services.GetRequiredService<JsonConfigStore>();
    internal CancellationToken Cancellation => _shutdown.Token;

    internal static async Task RunAsync(Func<TestDesktop, Task> test, Action<TestDesktop>? seed = null,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? reply = null,
        Type? appBuilderType = null)
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var session = HeadlessUnitTestSession.StartNew(appBuilderType ?? typeof(HeadlessTestAppBuilder));
        await session.Dispatch(async () =>
        {
            await using var desktop = new TestDesktop(cancellation, reply);
            if (seed is not null)
            {
                desktop.Databases.InitializeLibrary();
                seed(desktop);
            }

            await desktop.Model.InitializeAsync(desktop.Cancellation);
            Assert.True(desktop.Model.IsReady, desktop.Model.Notifications.FirstOrDefault()?.Message);
            desktop.Window.Show();
            await test(desktop);
            return true;
        }, cancellation);
    }

    internal string CreateFile(string relativePath)
    {
        string path = Path.Combine(_directory.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    internal GameScanCandidate CreateScanCandidate(string title, string relativeExecutable)
    {
        string executable = CreateFile(relativeExecutable);
        return new GameScanCandidate(title, Path.GetDirectoryName(executable)!, executable, null, false, false, false);
    }

    internal GameScanCandidate CreateBatchCandidate(int index) =>
        CreateScanCandidate($"游戏 {index}", Path.Combine($"game-{index}", "start.exe"));

    internal async Task OpenLibraryAsync()
    {
        Model.OpenLibraryCommand.Execute(null);
        await WaitUntilAsync(() => Window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "LibraryGrid"), "library page");
    }

    internal Button Action(string automationName) => Window.GetVisualDescendants().OfType<Button>().Single(button =>
        button.IsEffectivelyVisible && AutomationProperties.GetName(button) == automationName);

    internal static T Control<T>(Control scope, string name) where T : Control =>
        Assert.IsType<T>(scope.FindControl<T>(name)
            ?? scope.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name)
            ?? scope.GetLogicalDescendants().OfType<T>().SingleOrDefault(control => control.Name == name));

    internal static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"Button is unavailable: {button.Name}");
        new ButtonAutomationPeer(button).Invoke();
    }

    internal async Task<T> DialogAsync<T>() where T : Window
    {
        IEnumerable<T> Windows() => Window.OwnedWindows.Concat(Window.WorkWindows).OfType<T>();
        await WaitUntilAsync(() => Windows().Any(dialog => dialog.IsVisible), typeof(T).Name);
        return Assert.Single(Windows(), dialog => dialog.IsVisible);
    }

    internal async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(15, Cancellation);
        Assert.True(condition(), $"Timed out waiting for {description}. Notification: {Model.Notifications.FirstOrDefault()?.Message}");
    }

    internal static HttpClient CreateHttpClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? reply) =>
        new(new FixtureHttpHandler(reply));

    internal static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    public async ValueTask DisposeAsync()
    {
        foreach (var dialog in Window.OwnedWindows.Concat(Window.WorkWindows).Reverse().ToArray())
            dialog.Close();
        Window.Close();
        await _shutdown.CancelAsync();
        await _services.DisposeAsync();
        _http.Dispose();
        _shutdown.Dispose();
        // Closing a view detaches thumbnails while a decode can still be finishing its file read.
        for (int attempt = 0;; attempt++)
        {
            try
            {
                _directory.Delete(recursive: true);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                await Task.Delay(20, CancellationToken.None);
            }
        }
    }

    private sealed class FixtureHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply?.Invoke(request, cancellationToken)
            ?? throw new InvalidOperationException($"Unexpected HTTP request to {request.RequestUri}.");
    }
}
