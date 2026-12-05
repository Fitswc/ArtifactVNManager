using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless;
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
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-desktop-" + Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _shutdown;
    private readonly HttpClient _http;
    private readonly ServiceProvider _services;

    internal TestDesktop(CancellationToken cancellationToken,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? reply = null)
    {
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _http = new HttpClient(new ReplyHandler(reply ?? DefaultReply));
        _services = new ServiceCollection()
            .AddArtifactVNManagerInfrastructure(new AppDataPaths(_root))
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
    internal GameRepository Games => _services.GetRequiredService<GameRepository>();
    internal JsonConfigStore Config => _services.GetRequiredService<JsonConfigStore>();
    internal CancellationToken Cancellation => _shutdown.Token;

    internal static async Task RunAsync(Func<TestDesktop, Task> test, Action<TestDesktop>? seed = null)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        await session.Dispatch(async () =>
        {
            await using var desktop = new TestDesktop(TestContext.Current.CancellationToken);
            seed?.Invoke(desktop);
            await desktop.Model.InitializeAsync(desktop.Cancellation);
            await test(desktop);
        }, TestContext.Current.CancellationToken);
    }

    private static Task<HttpResponseMessage> DefaultReply(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    public async ValueTask DisposeAsync()
    {
        Window.DataContext = null;
        Window.Close();
        _shutdown.Cancel();
        await _services.DisposeAsync();
        _http.Dispose();
        _shutdown.Dispose();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class ReplyHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => reply(request, cancellationToken);
    }
}
