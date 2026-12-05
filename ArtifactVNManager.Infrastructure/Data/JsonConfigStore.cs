using System;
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
    public const int DefaultVideoDownloadConcurrency = 2;
    public const int DefaultYtDlpConcurrentFragments = 1;
    public const int DefaultHlsSegmentConcurrency = 6;

    public string Theme { get; init; } = "system";
    public bool GpuAccelerationEnabled { get; init; } = true;
    public string? HomeMediaPath { get; init; }
    public bool HomeOpeningVideoEnabled { get; init; } = true;
    public string HomeVideoEndBehavior { get; init; } = "loop";
    public string VideoDecodeMode { get; init; } = "auto";
    public int YtDlpConcurrentFragments { get; init; } = DefaultYtDlpConcurrentFragments;
    public int HlsSegmentConcurrency { get; init; } = DefaultHlsSegmentConcurrency;
    public string? TranslationApiUrl { get; init; }
    public string? TranslationModel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TranslationApiKey { get; init; }
    public int ImageDownloadConcurrency { get; init; } = DefaultImageDownloadConcurrency;
    public int PortraitDownloadConcurrency { get; init; } = DefaultImageDownloadConcurrency;
    public int VideoDownloadConcurrency { get; init; } = DefaultVideoDownloadConcurrency;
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
[JsonSerializable(typeof(PresentationReplacementFields))]
[JsonSerializable(typeof(GamePresentation))]
internal partial class ConfigJsonContext : JsonSerializerContext;

public sealed class JsonConfigStore(AppDataPaths paths)
{
    private const string SettingsFile = "settings.json";
    private const string PluginsFile = "plugins.json";
    private const string ScrapersFile = "scrapers.json";

    private static ConfigJsonContext Json => ConfigJsonContext.Default;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(paths.ConfigDirectory);
        await CreateIfMissingAsync(SettingsFile, new AppSettings(), Json.AppSettings, cancellationToken);
        await CreateIfMissingAsync(PluginsFile, [], Json.DictionaryStringBoolean, cancellationToken);
        await CreateIfMissingAsync(ScrapersFile, new ScraperSettings(), Json.ScraperSettings, cancellationToken);
        await CreateIfMissingAsync("layout.json", [], Json.DictionaryStringJsonElement, cancellationToken);
    }

    public Task<AppSettings> ReadSettingsAsync(CancellationToken cancellationToken = default) =>
        ReadSettingsCoreAsync(cancellationToken);

    private async Task<AppSettings> ReadSettingsCoreAsync(CancellationToken cancellationToken)
    {
        var settings = await ReadAsync(SettingsFile, Json.AppSettings, cancellationToken).ConfigureAwait(false);
        var secrets = new SecretProtector(paths);
        var withKey = settings with
        {
            TranslationApiKey = secrets.Unprotect(settings.TranslationApiKey)
        };
        var cleaned = RemoveRetiredTranslationSettings(withKey);
        if (!ReferenceEquals(cleaned, withKey))
            await WriteSettingsAsync(cleaned, cancellationToken).ConfigureAwait(false);
        return cleaned;
    }

    public string ScrapersPath => ConfigPath(ScrapersFile);

    internal Task<ScraperSettings> ReadScrapersAsync(CancellationToken cancellationToken) =>
        ReadAsync(ScrapersFile, Json.ScraperSettings, cancellationToken);

    public Task WriteSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var cleaned = RemoveRetiredTranslationSettings(settings);
        var secrets = new SecretProtector(paths);
        return WriteAsync(SettingsFile, cleaned with
        {
            TranslationApiKey = secrets.Protect(cleaned.TranslationApiKey)
        }, Json.AppSettings, overwrite: true, cancellationToken);
    }

    private static AppSettings RemoveRetiredTranslationSettings(AppSettings settings)
    {
        if (settings.AdditionalSettings is not { Count: > 0 } additional)
            return settings;

        Dictionary<string, JsonElement>? remaining = null;
        foreach (string name in additional.Keys)
        {
            if (!name.Equals("deepLApiUrl", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("deepLApiKey", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("translationProvider", StringComparison.OrdinalIgnoreCase))
                continue;

            remaining ??= new Dictionary<string, JsonElement>(additional, StringComparer.Ordinal);
            remaining.Remove(name);
        }

        return remaining is null ? settings : settings with { AdditionalSettings = remaining };
    }

    internal Task<Dictionary<string, bool>> ReadPluginsAsync(CancellationToken cancellationToken) =>
        ReadAsync(PluginsFile, Json.DictionaryStringBoolean, cancellationToken);

    internal Task WritePluginsAsync(Dictionary<string, bool> plugins, CancellationToken cancellationToken) =>
        WriteAsync(PluginsFile, plugins, Json.DictionaryStringBoolean, overwrite: true, cancellationToken);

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

            // 同目录的临时文件写完后才替换正式配置，避免读取者读到半写入的内容。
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
