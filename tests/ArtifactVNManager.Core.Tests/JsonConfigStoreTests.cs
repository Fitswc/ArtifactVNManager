using System;
using System.IO;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Data;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class JsonConfigStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-config-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;

    public JsonConfigStoreTests() => _paths = new AppDataPaths(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task InitializeCreatesFilesAndTranslationDefaultsAreEmpty()
    {
        var store = new JsonConfigStore(_paths);
        await store.InitializeAsync(TestContext.Current.CancellationToken);

        var settings = await store.ReadSettingsAsync(TestContext.Current.CancellationToken);

        Assert.Null(settings.TranslationApiUrl);
        Assert.Null(settings.TranslationModel);
        Assert.Null(settings.TranslationApiKey);
        Assert.Equal("loop", settings.HomeVideoEndBehavior);
    }

    [Fact]
    public async Task ApiKeyIsEncryptedOnDiskAndDecryptedOnRead()
    {
        var store = new JsonConfigStore(_paths);
        await store.InitializeAsync(TestContext.Current.CancellationToken);
        await store.WriteSettingsAsync(new AppSettings
        {
            TranslationApiUrl = "https://api.example.com/v1",
            TranslationModel = "model-x",
            TranslationApiKey = "sk-secret-value"
        }, TestContext.Current.CancellationToken);

        string file = Path.Combine(_paths.ConfigDirectory, "settings.json");
        string text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("sk-secret-value", text);
        Assert.Contains("aes:", text);

        var settings = await store.ReadSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("sk-secret-value", settings.TranslationApiKey);
        Assert.Equal("https://api.example.com/v1", settings.TranslationApiUrl);
        Assert.Equal("model-x", settings.TranslationModel);
    }

    [Fact]
    public async Task LegacyPlaintextKeyIsReadable()
    {
        Directory.CreateDirectory(_paths.ConfigDirectory);
        await File.WriteAllTextAsync(Path.Combine(_paths.ConfigDirectory, "settings.json"),
            """{"translationApiKey":"legacy-key"}""", TestContext.Current.CancellationToken);
        var store = new JsonConfigStore(_paths);

        var settings = await store.ReadSettingsAsync(TestContext.Current.CancellationToken);

        Assert.Equal("legacy-key", settings.TranslationApiKey);
    }
}
