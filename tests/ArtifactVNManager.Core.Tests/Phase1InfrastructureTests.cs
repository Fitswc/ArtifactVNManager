using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Plugins;
using ArtifactVNManager.Infrastructure;
using ArtifactVNManager.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ArtifactVNManager.Core.Tests.SqliteFixture;

namespace ArtifactVNManager.Core.Tests;

public sealed class Phase1InfrastructureTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArtifactVNManager-");
    private AppDataPaths Paths => new(_directory.FullName);
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void DatabasesUseWalAndKeepIndependentDataAfterRestart()
    {
        var paths = Paths;
        var databases = new LocalDatabases(paths);
        databases.InitializeLibrary();
        databases.InitializeTelemetry();
        using (var library = Open(paths.LibraryDatabase))
        using (var telemetry = Open(paths.TelemetryDatabase))
        {
            Assert.Equal("wal", ExecuteScalar(library, "PRAGMA journal_mode;"));
            Assert.Equal("wal", ExecuteScalar(telemetry, "PRAGMA journal_mode;"));
            Assert.Equal(0L, ExecuteScalar(telemetry, "SELECT count(*) FROM sqlite_master WHERE name = 'games';"));
            Assert.Equal(0L, ExecuteScalar(library, "SELECT count(*) FROM sqlite_master WHERE name = 'play_sessions';"));
            ExecuteScalar(library, """
                         INSERT INTO games(id, title, notes_file_path, created_at, updated_at)
                         VALUES ('id', '待安装作品', 'notes/id.md', '2026-11-30', '2026-11-30');
                         """);
            ExecuteScalar(telemetry, """
                           INSERT INTO play_sessions(id, game_id, started_at, ended_at, duration_sec)
                           VALUES ('session', 'id', '2026-11-30', '2026-11-30', 60);
                           """);
        }

        databases.InitializeLibrary();
        databases.InitializeTelemetry();
        using var reopenedLibrary = Open(paths.LibraryDatabase);
        using var reopenedTelemetry = Open(paths.TelemetryDatabase);
        Assert.Equal("not_installed", ExecuteScalar(reopenedLibrary, "SELECT local_status FROM games;"));
        Assert.Equal(60L, ExecuteScalar(reopenedTelemetry, "SELECT duration_sec FROM play_sessions;"));
    }

    [Fact]
    public void UnexpectedDatabaseVersionIsRejectedWithoutReplacingTheDatabase()
    {
        var paths = Paths;
        var databases = new LocalDatabases(paths);
        databases.InitializeLibrary();
        using var library = Open(paths.LibraryDatabase);
        ExecuteScalar(library, "PRAGMA user_version = 42;");
        Assert.Throws<InvalidDataException>(databases.InitializeLibrary);
        Assert.Equal(42L, ExecuteScalar(library, "PRAGMA user_version;"));
    }

    [Fact]
    public void NewLibraryHasNoGames()
    {
        var databases = new LocalDatabases(Paths);
        databases.InitializeLibrary();

        Assert.Empty(databases.ReadLibraryGames(CancellationToken.None));
    }

    [Fact]
    public void LibraryReadReturnsGameDetailsAndSortsByRecentActivity()
    {
        var paths = Paths;
        var databases = new LocalDatabases(paths);
        databases.InitializeLibrary();
        string installDirectory = Path.Combine(paths.RootDirectory, "installed games", "station");
        string executable = Path.Combine(installDirectory, "station.exe");
        Directory.CreateDirectory(installDirectory);
        File.WriteAllText(executable, "");
        string banner = Path.GetFullPath("../shared media/station.webp", paths.RootDirectory);
        SeedLibrary(paths.LibraryDatabase, installDirectory, executable, banner);

        var games = databases.ReadLibraryGames(CancellationToken.None);

        Assert.Collection(games,
            played =>
            {
                Assert.Equal("played", played.Id);
                Assert.Equal("海风经过的站台", played.Title);
                Assert.Equal("潮風の駅", played.OriginalTitle);
                Assert.Equal("海风站台", played.TranslatedTitle);
                Assert.Equal("白潮工作室", played.Developer);
                Assert.Equal("2023-09-14", played.ReleaseDate);
                Assert.Equal(8.5, played.Rating);
                Assert.Equal(Path.Combine(paths.RootDirectory, "art", "cover.webp"), played.CoverPath);
                Assert.Equal(banner, played.BannerPath);
                Assert.Equal(installDirectory, played.InstallDirectory);
                Assert.Equal(executable, played.ExecutablePath);
                Assert.Equal("--windowed", played.LaunchArguments);
                Assert.Equal("installed", played.LocalStatus);
                Assert.Equal(3605L, played.PlaytimeSeconds);
                Assert.Equal(new[] { "海边", "日常" }, played.Tags);
            },
            newer =>
            {
                Assert.Equal("newer", newer.Id);
                Assert.Null(newer.CoverPath);
                Assert.Null(newer.BannerPath);
                Assert.Empty(newer.Tags);
            },
            older =>
            {
                Assert.Equal("older", older.Id);
                Assert.Equal("not_installed", older.LocalStatus);
                Assert.Null(older.Rating);
                Assert.Empty(older.Tags);
            });
    }

    [Fact]
    public void LibraryReadWithGamesObservesCancellation()
    {
        var paths = Paths;
        var databases = new LocalDatabases(paths);
        databases.InitializeLibrary();
        SeedLibrary(paths.LibraryDatabase, paths.RootDirectory, Path.Combine(paths.RootDirectory, "station.exe"),
            Path.Combine(paths.RootDirectory, "banner.webp"));
        var cancellation = new CancellationToken(canceled: true);

        var error = Assert.Throws<OperationCanceledException>(() => databases.ReadLibraryGames(cancellation));

        Assert.Equal(cancellation, error.CancellationToken);
    }

    [Fact]
    public async Task ConfigurationInitializesAndPreservesSavedAndUnknownSettings()
    {
        var paths = Paths;
        var config = new JsonConfigStore(paths);
        await config.InitializeAsync(TestCancellation);
        var file = Path.Combine(paths.ConfigDirectory, "settings.json");
        await File.WriteAllTextAsync(file, """{"theme":"light","unknown":{"keep":true}}""", TestCancellation);
        var settings = await config.ReadSettingsAsync(TestCancellation);
        Assert.Null(settings.HomeMediaPath);
        await config.WriteSettingsAsync(settings with { Theme = "dark" }, TestCancellation);
        await config.InitializeAsync(TestCancellation);

        Assert.Equal("dark", (await config.ReadSettingsAsync(TestCancellation)).Theme);
        using var contents = JsonDocument.Parse(await File.ReadAllTextAsync(file, TestCancellation));
        Assert.True(contents.RootElement.GetProperty("unknown").GetProperty("keep").GetBoolean());
        foreach (var name in new[] { "plugins.json", "layout.json", "scrapers.json" })
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(paths.ConfigDirectory, name), TestCancellation));
            Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
        }
        Assert.Empty(Directory.GetFiles(paths.ConfigDirectory, "*.tmp"));
    }

    [Fact]
    public async Task RetiredTranslationSettingsAreRemovedOnRead()
    {
        var config = new JsonConfigStore(Paths);
        await config.InitializeAsync(TestCancellation);
        string file = Path.Combine(Paths.ConfigDirectory, "settings.json");
        await File.WriteAllTextAsync(file, """
            {
              "theme": "dark",
              "translationProvider": "deepl",
              "deepLApiUrl": "https://api-free.deepl.com/v2/translate",
              "deepLApiKey": "secret",
              "unknown": { "keep": true }
            }
            """, TestCancellation);

        var settings = await config.ReadSettingsAsync(TestCancellation);

        Assert.Equal("dark", settings.Theme);
        using var contents = JsonDocument.Parse(await File.ReadAllTextAsync(file, TestCancellation));
        Assert.False(contents.RootElement.TryGetProperty("translationProvider", out _));
        Assert.False(contents.RootElement.TryGetProperty("deepLApiUrl", out _));
        Assert.False(contents.RootElement.TryGetProperty("deepLApiKey", out _));
        Assert.True(contents.RootElement.GetProperty("unknown").GetProperty("keep").GetBoolean());
    }

    [Fact]
    public async Task CancelledSettingsWritePreservesThePreviousFileAndLeavesNoTemporaryFile()
    {
        var config = new JsonConfigStore(Paths);
        await config.InitializeAsync(TestCancellation);
        string path = Path.Combine(Paths.ConfigDirectory, "settings.json");
        string before = await File.ReadAllTextAsync(path, TestCancellation);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            config.WriteSettingsAsync(new AppSettings { Theme = "dark" }, new CancellationToken(canceled: true)));

        Assert.Equal(before, await File.ReadAllTextAsync(path, TestCancellation));
        Assert.Empty(Directory.GetFiles(Paths.ConfigDirectory, "*.tmp"));
    }

    [Fact]
    public async Task NullSettingsFileIsReportedAndRemainsAvailableForRecovery()
    {
        var config = new JsonConfigStore(Paths);
        await config.InitializeAsync(TestCancellation);
        string path = Path.Combine(Paths.ConfigDirectory, "settings.json");
        await File.WriteAllTextAsync(path, "null", TestCancellation);

        await config.InitializeAsync(TestCancellation);

        await Assert.ThrowsAsync<InvalidDataException>(() => config.ReadSettingsAsync(TestCancellation));
        Assert.Equal("null", await File.ReadAllTextAsync(path, TestCancellation));
    }

    [Fact]
    public async Task HomeMediaSelectionSurvivesRestartAndCanBeCleared()
    {
        var paths = Paths;
        var config = new JsonConfigStore(paths);
        await config.InitializeAsync(TestCancellation);
        string mediaPath = Path.Combine(paths.RootDirectory, "本地媒体", "游戏预告.mp4");
        var settings = await config.ReadSettingsAsync(TestCancellation);
        await config.WriteSettingsAsync(settings with { HomeMediaPath = mediaPath }, TestCancellation);

        var reopened = new JsonConfigStore(paths);
        await reopened.InitializeAsync(TestCancellation);
        var saved = await reopened.ReadSettingsAsync(TestCancellation);
        Assert.Equal(mediaPath, saved.HomeMediaPath);

        await reopened.WriteSettingsAsync(saved with { Theme = "dark" }, TestCancellation);
        var updated = await reopened.ReadSettingsAsync(TestCancellation);
        Assert.Equal(mediaPath, updated.HomeMediaPath);

        await reopened.WriteSettingsAsync(updated with { HomeMediaPath = null }, TestCancellation);
        var cleared = await new JsonConfigStore(paths).ReadSettingsAsync(TestCancellation);
        Assert.Null(cleared.HomeMediaPath);
        Assert.Equal("dark", cleared.Theme);
    }

    [Fact]
    public async Task HomeVideoEndBehaviorDefaultsToLoopAndSurvivesRestart()
    {
        var paths = Paths;
        var config = new JsonConfigStore(paths);
        await config.InitializeAsync(TestCancellation);
        string file = Path.Combine(paths.ConfigDirectory, "settings.json");

        // Settings written before this option existed read as the default.
        await File.WriteAllTextAsync(file, """{"theme":"dark"}""", TestCancellation);
        Assert.Equal("loop", (await config.ReadSettingsAsync(TestCancellation)).HomeVideoEndBehavior);

        var settings = await config.ReadSettingsAsync(TestCancellation);
        await config.WriteSettingsAsync(settings with { HomeVideoEndBehavior = "rotate" }, TestCancellation);

        var saved = await new JsonConfigStore(paths).ReadSettingsAsync(TestCancellation);
        Assert.Equal("rotate", saved.HomeVideoEndBehavior);
        Assert.Contains("\"homeVideoEndBehavior\": \"rotate\"", await File.ReadAllTextAsync(file, TestCancellation));
    }

    [Fact]
    public async Task VideoDecodeModeDefaultsToAutoAndSurvivesRestart()
    {
        var paths = Paths;
        var config = new JsonConfigStore(paths);
        await config.InitializeAsync(TestCancellation);

        Assert.Equal("auto", (await config.ReadSettingsAsync(TestCancellation)).VideoDecodeMode);
        Assert.Equal(1, (await config.ReadSettingsAsync(TestCancellation)).YtDlpConcurrentFragments);
        Assert.Equal(6, (await config.ReadSettingsAsync(TestCancellation)).HlsSegmentConcurrency);

        var settings = await config.ReadSettingsAsync(TestCancellation);
        await config.WriteSettingsAsync(settings with
        {
            VideoDecodeMode = "software",
            YtDlpConcurrentFragments = 4,
            HlsSegmentConcurrency = 8
        }, TestCancellation);

        var saved = await new JsonConfigStore(paths).ReadSettingsAsync(TestCancellation);
        Assert.Equal("software", saved.VideoDecodeMode);
        Assert.Equal(4, saved.YtDlpConcurrentFragments);
        Assert.Equal(8, saved.HlsSegmentConcurrency);
    }

    [Fact]
    public async Task PluginScopesAreIndependentAndSettingsAreRestoredOnRestart()
    {
        int firstScope;
        await using (var provider = BuildHost())
        {
            var (host, probe) = await InitializeHost(provider);
            Assert.False(Assert.Single(host.Plugins).IsEnabled);

            await Task.WhenAll(host.SetEnabledAsync("test", true, TestCancellation), host.SetEnabledAsync("test", true, TestCancellation));
            firstScope = Assert.Single(probe.Activated);
            Assert.True(Assert.Single(host.Plugins).IsEnabled);

            await host.SetEnabledAsync("test", false, TestCancellation);
            Assert.False(Assert.Single(host.Plugins).IsEnabled);
            Assert.Equal(firstScope, Assert.Single(probe.Disposed));
            Assert.True(probe.TokenWasCancelled);

            await host.SetEnabledAsync("test", true, TestCancellation);
            Assert.Equal(2, probe.Activated.Count);
            Assert.NotEqual(firstScope, probe.Activated[1]);
        }

        await using var reopened = BuildHost();
        var (restored, restoredProbe) = await InitializeHost(reopened);
        await restored.InitializeAsync(TestCancellation);
        Assert.True(Assert.Single(restored.Plugins).IsEnabled);
        Assert.Single(restoredProbe.Activated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedActivationOrSaveReleasesTheScopeAndLeavesThePluginDisabled(bool failActivation)
    {
        await using var provider = BuildHost();
        var (host, probe) = await InitializeHost(provider);
        var preferencesPath = Path.Combine(Paths.ConfigDirectory, "plugins.json");
        if (failActivation)
            probe.FailActivation = true;
        else
        {
            File.Delete(preferencesPath);
            Directory.CreateDirectory(preferencesPath);
        }

        var error = await Record.ExceptionAsync(() => host.SetEnabledAsync("test", true, TestCancellation));
        Assert.NotNull(error);
        Assert.False(Assert.Single(host.Plugins).IsEnabled);
        Assert.Equal(Assert.Single(probe.Activated), Assert.Single(probe.Disposed));
        Assert.True(probe.TokenWasCancelled);

        if (!failActivation)
        {
            Directory.Delete(preferencesPath);
            await provider.GetRequiredService<JsonConfigStore>().InitializeAsync(TestCancellation);
        }
        using var preferences = JsonDocument.Parse(await File.ReadAllTextAsync(preferencesPath, TestCancellation));
        Assert.False(preferences.RootElement.TryGetProperty("test", out _));

        probe.FailActivation = false;
        await host.SetEnabledAsync("test", true, TestCancellation);
        Assert.True(Assert.Single(host.Plugins).IsEnabled);
    }

    [Fact]
    public async Task FailedActivationAndCleanupReportBothErrorsAndReleaseTheScope()
    {
        await using var provider = BuildHost();
        var (host, probe) = await InitializeHost(provider);
        probe.FailActivation = true;
        probe.FailDeactivation = true;

        var failure = await Assert.ThrowsAsync<AggregateException>(() => host.SetEnabledAsync("test", true, TestCancellation));

        Assert.Collection(failure.InnerExceptions,
            error => Assert.Equal("Test activation failure", error.Message),
            error => Assert.Equal("Test deactivation failure", error.Message));
        Assert.False(Assert.Single(host.Plugins).IsEnabled);
        Assert.Equal(Assert.Single(probe.Activated), Assert.Single(probe.Disposed));
        Assert.True(probe.TokenWasCancelled);
    }

    [Fact]
    public async Task HostShutdownReleasesAllPluginScopesEvenWhenOneDeactivationFails()
    {
        var healthy = new PluginProbe();
        await using var provider = BuildHost(healthy);
        var (host, failing) = await InitializeHost(provider);
        await host.SetEnabledAsync("test", true, TestCancellation);
        await host.SetEnabledAsync("second", true, TestCancellation);
        int failingScope = Assert.Single(failing.Activated);
        int healthyScope = Assert.Single(healthy.Activated);
        failing.FailDeactivation = true;

        var failure = await Assert.ThrowsAsync<AggregateException>(() => provider.DisposeAsync().AsTask());

        Assert.Equal("Test deactivation failure", Assert.Single(failure.InnerExceptions).Message);
        Assert.All(host.Plugins, plugin => Assert.False(plugin.IsEnabled));
        Assert.Equal(failingScope, Assert.Single(failing.Disposed));
        Assert.Equal(healthyScope, Assert.Single(healthy.Disposed));
        Assert.True(failing.TokenWasCancelled);
        Assert.True(healthy.TokenWasCancelled);
    }

    [Fact]
    public async Task EarlyEnableDoesNotActivateAPluginAndCanBeRetriedAfterInitialization()
    {
        await using var provider = BuildHost();
        var host = provider.GetRequiredService<IPluginHost>();
        var probe = provider.GetRequiredService<PluginProbe>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SetEnabledAsync("test", true, TestCancellation));
        Assert.Empty(probe.Activated);
        Assert.False(Assert.Single(host.Plugins).IsEnabled);

        await InitializeHost(provider);
        await host.SetEnabledAsync("test", true, TestCancellation);
        Assert.Single(probe.Activated);
        Assert.True(Assert.Single(host.Plugins).IsEnabled);
    }

    private ServiceProvider BuildHost(PluginProbe? second = null)
    {
        var services = new ServiceCollection()
            .AddArtifactVNManagerInfrastructure(Paths)
            .AddSingleton<PluginProbe>()
            .AddArtifactVNManagerPlugin(new("test", "Test", "", new Version(1, 0), "Test"),
                static provider => new TestPlugin(provider.GetRequiredService<PluginProbe>()));
        if (second is not null)
            services.AddArtifactVNManagerPlugin(new("second", "Second", "", new Version(1, 0), "Second"), _ => new SecondTestPlugin(second));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static async Task<(IPluginHost, PluginProbe)> InitializeHost(ServiceProvider provider)
    {
        await provider.GetRequiredService<JsonConfigStore>().InitializeAsync(TestCancellation);
        var host = provider.GetRequiredService<IPluginHost>();
        await host.InitializeAsync(TestCancellation);
        return (host, provider.GetRequiredService<PluginProbe>());
    }

    private static void SeedLibrary(string databasePath, string installDirectory, string executable, string banner)
    {
        using var fixture = typeof(Phase1InfrastructureTests).Assembly
                .GetManifestResourceStream("ArtifactVNManager.Tests.LibraryGames.sql")
            ?? throw new InvalidOperationException("The library game test fixture is missing.");
        using var reader = new StreamReader(fixture);
        using var connection = Open(databasePath);
        using var command = connection.CreateCommand();
        command.CommandText = reader.ReadToEnd();
        command.Parameters.AddWithValue("$installDir", installDirectory);
        command.Parameters.AddWithValue("$executable", executable);
        command.Parameters.AddWithValue("$banner", banner);
        command.ExecuteNonQuery();
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed class PluginProbe
    {
        public System.Collections.Generic.List<int> Activated { get; } = [];
        public System.Collections.Generic.List<int> Disposed { get; } = [];
        public bool TokenWasCancelled { get; set; }
        public bool FailActivation { get; set; }
        public bool FailDeactivation { get; set; }
    }

    private class TestPlugin(PluginProbe probe) : IVnPlugin, IAsyncDisposable
    {
        private CancellationToken _token;
        private int _scope;

        public Task OnActivatedAsync(CancellationToken lifetime)
        {
            _token = lifetime;
            _scope = probe.Activated.Count + 1;
            probe.Activated.Add(_scope);
            if (probe.FailActivation)
                throw new InvalidOperationException("Test activation failure");
            return Task.CompletedTask;
        }

        public Task OnDeactivatedAsync()
        {
            probe.TokenWasCancelled = _token.IsCancellationRequested;
            if (probe.FailDeactivation)
                throw new InvalidOperationException("Test deactivation failure");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            probe.Disposed.Add(_scope);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SecondTestPlugin(PluginProbe probe) : TestPlugin(probe);
}
