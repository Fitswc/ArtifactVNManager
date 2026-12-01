using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GalManager.Core.Library;
using GalManager.Infrastructure.Data;

namespace GalManager.Infrastructure.Metadata;

public sealed class ScraperManager(JsonConfigStore config, VndbScraper vndb, BangumiScraper bangumi, HttpClient? customClient = null)
{
    public IReadOnlyList<IMetadataScraper> BuiltInSources => [vndb, bangumi];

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
        AddBuiltIn(vndb, 0);
        AddBuiltIn(bangumi, 10);
        foreach (var source in options.Values.Where(source => source.Enabled))
            sources.Add((new CustomHttpScraper(source, customClient), source.Priority ?? 100));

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
}
