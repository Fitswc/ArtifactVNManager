using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Plugins;
using GalManager.Infrastructure;
using GalManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GalManager.Core.Tests;

public sealed class Phase1InfrastructureTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("GalManager-");
    private AppDataPaths Paths => new(_directory.FullName);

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
            Assert.Equal("wal", Sql(library, "PRAGMA journal_mode;"));
            Assert.Equal("wal", Sql(telemetry, "PRAGMA journal_mode;"));
            Assert.Equal(0L, Sql(telemetry, "SELECT count(*) FROM sqlite_master WHERE name = 'games';"));
            Assert.Equal(0L, Sql(library, "SELECT count(*) FROM sqlite_master WHERE name = 'play_sessions';"));
            Sql(library, """
                         INSERT INTO games(id, title, notes_file_path, created_at, updated_at)
                         VALUES ('id', '待安装作品', 'notes/id.md', '2026-11-30', '2026-11-30');
                         """);
            Sql(telemetry, """
                           INSERT INTO play_sessions(id, game_id, started_at, ended_at, duration_sec)
                           VALUES ('session', 'id', '2026-11-30', '2026-11-30', 60);
                           """);
        }

        databases.InitializeLibrary();
        databases.InitializeTelemetry();
        using var reopenedLibrary = Open(paths.LibraryDatabase);
        using var reopenedTelemetry = Open(paths.TelemetryDatabase);
        Assert.Equal("not_installed", Sql(reopenedLibrary, "SELECT local_status FROM games;"));
        Assert.Equal(60L, Sql(reopenedTelemetry, "SELECT duration_sec FROM play_sessions;"));
    }

    [Fact]
    public void UnexpectedDatabaseVersionIsRejectedWithoutReplacingTheDatabase()
    {
        var paths = Paths;
        var databases = new LocalDatabases(paths);
        databases.InitializeLibrary();
        using var library = Open(paths.LibraryDatabase);
        Sql(library, "PRAGMA user_version = 42;");
        Assert.Throws<InvalidDataException>(databases.InitializeLibrary);
        Assert.Equal(42L, Sql(library, "PRAGMA user_version;"));
    }

    [Fact]
    public async Task ConfigurationInitializesAndPreservesSavedAndUnknownSettings()
    {
        var paths = Paths;
        var config = new JsonConfigStore(paths);
        await config.InitializeAsync();
        var file = Path.Combine(paths.ConfigDirectory, "settings.json");
        await File.WriteAllTextAsync(file, """{"theme":"light","unknown":{"keep":true}}""");
        var settings = await config.ReadSettingsAsync();
        await config.WriteSettingsAsync(settings with { Theme = "dark" });
        await config.InitializeAsync();

        Assert.Equal("dark", (await config.ReadSettingsAsync()).Theme);
        using var contents = JsonDocument.Parse(await File.ReadAllTextAsync(file));
        Assert.True(contents.RootElement.GetProperty("unknown").GetProperty("keep").GetBoolean());
        foreach (var name in new[] { "plugins.json", "layout.json", "scrapers.json" })
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(paths.ConfigDirectory, name)));
            Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
        }
        Assert.Empty(Directory.GetFiles(paths.ConfigDirectory, "*.tmp"));
    }

    [Fact]
    public async Task PluginScopesAreIndependentAndSettingsAreRestoredOnRestart()
    {
        int firstScope;
        await using (var provider = BuildHost())
        {
            var (host, probe) = await InitializeHost(provider);
            Assert.False(Assert.Single(host.Plugins).IsEnabled);

            await Task.WhenAll(host.SetEnabledAsync("test", true), host.SetEnabledAsync("test", true));
            firstScope = Assert.Single(probe.Activated);
            Assert.True(Assert.Single(host.Plugins).IsEnabled);

            await host.SetEnabledAsync("test", false);
            Assert.False(Assert.Single(host.Plugins).IsEnabled);
            Assert.Equal(firstScope, Assert.Single(probe.Disposed));
            Assert.True(probe.TokenWasCancelled);

            await host.SetEnabledAsync("test", true);
            Assert.Equal(2, probe.Activated.Count);
            Assert.NotEqual(firstScope, probe.Activated[1]);
        }

        await using var reopened = BuildHost();
        var (restored, restoredProbe) = await InitializeHost(reopened);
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

        var error = await Record.ExceptionAsync(() => host.SetEnabledAsync("test", true));
        Assert.NotNull(error);
        Assert.False(Assert.Single(host.Plugins).IsEnabled);
        Assert.Equal(Assert.Single(probe.Activated), Assert.Single(probe.Disposed));
        Assert.True(probe.TokenWasCancelled);

        if (!failActivation)
        {
            Directory.Delete(preferencesPath);
            await provider.GetRequiredService<JsonConfigStore>().InitializeAsync();
        }
        using var preferences = JsonDocument.Parse(await File.ReadAllTextAsync(preferencesPath));
        Assert.False(preferences.RootElement.TryGetProperty("test", out _));

        probe.FailActivation = false;
        await host.SetEnabledAsync("test", true);
        Assert.True(Assert.Single(host.Plugins).IsEnabled);
    }

    private ServiceProvider BuildHost() => new ServiceCollection()
        .AddGalManagerInfrastructure(Paths)
        .AddSingleton<PluginProbe>()
        .AddGalManagerPlugin(new("test", "Test", "", new Version(1, 0), "Test"),
            static provider => new TestPlugin(provider.GetRequiredService<PluginProbe>()))
        .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

    private static async Task<(IPluginHost, PluginProbe)> InitializeHost(ServiceProvider provider)
    {
        await provider.GetRequiredService<JsonConfigStore>().InitializeAsync();
        var host = provider.GetRequiredService<IPluginHost>();
        await host.InitializeAsync();
        return (host, provider.GetRequiredService<PluginProbe>());
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static object? Sql(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed class PluginProbe
    {
        public System.Collections.Generic.List<int> Activated { get; } = [];
        public System.Collections.Generic.List<int> Disposed { get; } = [];
        public bool TokenWasCancelled { get; set; }
        public bool FailActivation { get; set; }
    }

    private sealed class TestPlugin(PluginProbe probe) : IVnPlugin, IAsyncDisposable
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
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            probe.Disposed.Add(_scope);
            return ValueTask.CompletedTask;
        }
    }
}
