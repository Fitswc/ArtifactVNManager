using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.Infrastructure.Data;

public sealed record AppSettings
{
    public const int DefaultImageDownloadConcurrency = 3;

    public string Theme { get; init; } = "system";
    public string? HomeMediaPath { get; init; }
    public int ImageDownloadConcurrency { get; init; } = DefaultImageDownloadConcurrency;
    public int PortraitDownloadConcurrency { get; init; } = DefaultImageDownloadConcurrency;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VndbToken { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalSettings { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Dictionary<string, bool>))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(ScraperSettings))]
[JsonSerializable(typeof(ScrapedGame))]
internal partial class ConfigJsonContext : JsonSerializerContext;

public sealed class JsonConfigStore(AppDataPaths paths)
{
    private static ConfigJsonContext Json => ConfigJsonContext.Default;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(paths.ConfigDirectory);
        await CreateIfMissingAsync("settings.json", new AppSettings(), Json.AppSettings, cancellationToken);
        await CreateIfMissingAsync("plugins.json", [], Json.DictionaryStringBoolean, cancellationToken);
        await CreateIfMissingAsync("scrapers.json", new ScraperSettings(), Json.ScraperSettings, cancellationToken);
        await CreateIfMissingAsync("layout.json", [], Json.DictionaryStringJsonElement, cancellationToken);
    }

    public Task<AppSettings> ReadSettingsAsync(CancellationToken cancellationToken = default) =>
        ReadAsync("settings.json", Json.AppSettings, cancellationToken);

    public string ScrapersPath => ConfigPath("scrapers.json");

    internal Task<ScraperSettings> ReadScrapersAsync(CancellationToken cancellationToken) =>
        ReadAsync("scrapers.json", Json.ScraperSettings, cancellationToken);

    public Task WriteSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default) =>
        WriteAsync("settings.json", settings, Json.AppSettings, overwrite: true, cancellationToken);

    internal Task<Dictionary<string, bool>> ReadPluginsAsync(CancellationToken cancellationToken) =>
        ReadAsync("plugins.json", Json.DictionaryStringBoolean, cancellationToken);

    internal Task WritePluginsAsync(Dictionary<string, bool> plugins, CancellationToken cancellationToken) =>
        WriteAsync("plugins.json", plugins, Json.DictionaryStringBoolean, overwrite: true, cancellationToken);

    private async Task<T> ReadAsync<T>(string name, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(ConfigPath(name), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, bufferSize: 4096, useAsync: true);
        return await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Invalid configuration in {name}.");
    }

    private Task CreateIfMissingAsync<T>(string name, T value, JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken) => File.Exists(ConfigPath(name))
        ? Task.CompletedTask
        : WriteAsync(name, value, typeInfo, overwrite: false, cancellationToken);

    private async Task WriteAsync<T>(string name, T value, JsonTypeInfo<T> typeInfo, bool overwrite,
        CancellationToken cancellationToken)
    {
        var path = ConfigPath(name);
        var temporaryPath = path + "." + System.Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, value, typeInfo, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporaryPath, path, overwrite);
            }
            catch (IOException) when (!overwrite && File.Exists(path))
            {
                // Another initializer already created the file.
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private string ConfigPath(string name) => Path.Combine(paths.ConfigDirectory, name);
}
