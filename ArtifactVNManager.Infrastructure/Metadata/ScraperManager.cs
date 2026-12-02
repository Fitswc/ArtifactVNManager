using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Data;

namespace ArtifactVNManager.Infrastructure.Metadata;

public sealed class ScraperManager(
    JsonConfigStore config,
    VndbScraper vndb,
    BangumiScraper bangumi,
    YmgalScraper ymgal,
    HttpClient? customClient = null)
{
    private readonly MixedScraper _mixed = new(vndb, ymgal, bangumi);
    public IReadOnlyList<IMetadataScraper> BuiltInSources => [_mixed, vndb, bangumi, ymgal];

    public async Task<IReadOnlyList<IMetadataScraper>> GetSourcesAsync(CancellationToken cancellationToken = default)
    {
        var settings = await config.ReadScrapersAsync(cancellationToken).ConfigureAwait(false);
        var options = new Dictionary<string, ScraperSourceSettings>(StringComparer.Ordinal);
        foreach (var source in settings.Sources ?? [])
        {
            if (source?.Id is not { Length: > 0 and <= 64 } id
                || id.Any(character => !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character)
                    && character is not ('-' or '_')))
                throw new InvalidDataException("scrapers.json 中的来源 ID 必须由小写字母、数字、横线或下划线组成。");
            if (!options.TryAdd(id, source))
                throw new InvalidDataException($"scrapers.json 中有重复的来源 ID（{id}）。");
        }

        var sources = new List<(IMetadataScraper Scraper, int Priority)>();
        options.Remove(_mixed.Id, out var mixedOption);
        AddBuiltIn(vndb, 0);
        AddBuiltIn(bangumi, 10);
        AddBuiltIn(ymgal, 20);
        var customSources = options.Values.Where(source => source.Enabled)
            .Select(source => (Scraper: (IMetadataScraper)new CustomHttpScraper(source, customClient), Priority: source.Priority ?? 100))
            .ToArray();
        if (mixedOption?.Enabled != false)
            sources.Insert(0, (customSources.Length == 0 ? _mixed : new MixedScraper(vndb, ymgal, bangumi,
                [.. customSources.Select(source => source.Scraper)]), mixedOption?.Priority ?? -100));
        sources.AddRange(customSources);

        return sources.OrderBy(source => source.Priority).Select(source => source.Scraper).ToArray();

        void AddBuiltIn(IMetadataScraper scraper, int defaultPriority)
        {
            options.Remove(scraper.Id, out var option);
            if (option?.Enabled != false)
                sources.Add((scraper, option?.Priority ?? defaultPriority));
        }
    }
}

internal sealed record ScraperSettings
{
    public ScraperSourceSettings?[]? Sources { get; init; } = [];
}

internal sealed record ScraperSourceSettings
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public bool Enabled { get; init; } = true;
    public int? Priority { get; init; }
    public string? SearchUrl { get; init; }
    public string? ResultsPath { get; init; }
    public ScraperFieldMappings Fields { get; init; } = new();
}

internal sealed record ScraperFieldMappings
{
    public string Id { get; init; } = "id";
    public string Title { get; init; } = "title";
    public string? OriginalTitle { get; init; } = "originalTitle";
    public string? ChineseTitle { get; init; } = "chineseTitle";
    public string? Developer { get; init; } = "developer";
    public string? ReleaseDate { get; init; } = "releaseDate";
    public string? Rating { get; init; } = "rating";
    public string? Description { get; init; } = "description";
    public string? CoverThumbnail { get; init; } = "coverThumbnail";
    public string? CoverOriginal { get; init; } = "coverOriginal";
    public string? Tags { get; init; } = "tags";
}
