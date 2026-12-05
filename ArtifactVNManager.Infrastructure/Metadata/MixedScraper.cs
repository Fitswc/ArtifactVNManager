using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Metadata;

public sealed class MixedScraper(
    VndbScraper vndb,
    YmgalScraper ymgal,
    BangumiScraper bangumi,
    IReadOnlyList<IMetadataScraper>? tagSources = null) : IMetadataScraperWithDetails
{
    public string Id => "mixed";
    public string Name => "智能混合源";

    public async Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken)
    {
        IMetadataScraper[] sources = [vndb, ymgal, bangumi];
        var pages = await Task.WhenAll(sources.Select(source => SearchSourceAsync(source, title))).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (pages.All(page => page.Result is null))
            throw pages[0].Error!;

        var query = GameNames.Keys(title);
        var exact = pages.Select(page => (page.Result?.Games ?? []).Where(game => GameNames.Keys(game).Overlaps(query)).ToArray()).ToArray();
        if (exact.All(matches => matches.Length <= 1))
        {
            var anchors = exact.SelectMany(matches => matches).ToArray();
            var anchorNames = anchors.SelectMany(GameNames.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? alternate = anchors.Select(game => game.OriginalTitle)
                .FirstOrDefault(name => name is not null && !query.Overlaps(GameNames.Keys(name)));
            if (alternate is not null)
            {
                var missing = Enumerable.Range(0, sources.Length).Where(index => pages[index].Result is { } page
                    && !page.Games.Any(game => anchorNames.Overlaps(GameNames.Keys(game))));
                await Task.WhenAll(missing.Select(index => LookUpAlternateAsync(index, alternate, anchorNames)))
                    .ConfigureAwait(false);
            }
        }

        var groups = new List<List<ScrapedGame>>();
        foreach (var page in pages)
        {
            var games = page.Result?.Games ?? [];
            var names = games.Select(GameNames.Keys).ToArray();
            var previous = groups.Select(group => group.SelectMany(GameNames.Keys)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)).ToArray();
            for (int i = 0; i < games.Count; i++)
            {
                var matches = Enumerable.Range(0, previous.Length).Where(index => previous[index].Overlaps(names[i])).ToArray();
                if (matches.Length == 1 && names.Count(previous[matches[0]].Overlaps) == 1)
                    groups[matches[0]].Add(games[i]);
                else
                    groups.Add([games[i]]);
            }
        }

        var merged = groups.Select(Merge).ToArray();
        if (merged.Length > 0 && tagSources is { Count: > 0 })
        {
            var tagPages = await Task.WhenAll(tagSources.Select(source => SearchSourceAsync(source, title))).ConfigureAwait(false);
            AddSourceTags(merged, tagPages.Select(page => page.Result));
        }

        return new ScraperSearchResult([.. merged.OrderByDescending(game => GameNames.Keys(game).Overlaps(query))],
            pages.Any(page => page.Result?.More == true));

        async Task LookUpAlternateAsync(int index, string alternate, HashSet<string> names)
        {
            var (result, _) = await SearchSourceAsync(sources[index], alternate).ConfigureAwait(false);
            if (result is null)
                return;
            var current = pages[index].Result!;
            pages[index] = (current with
            {
                Games =
                [
                    .. current.Games.Concat(result.Games.Where(game => names.Overlaps(GameNames.Keys(game))))
                        .DistinctBy(game => game.Id)
                ]
            }, null);
        }

        async Task<(ScraperSearchResult? Result, Exception? Error)> SearchSourceAsync(IMetadataScraper source, string queryTitle)
        {
            try
            {
                return (await source.SearchAsync(queryTitle, cancellationToken).ConfigureAwait(false), null);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsSourceError(error))
            {
                Trace.TraceWarning($"{source.Name}: {error.Message}");
                return (null, error);
            }
        }
    }

    // 仅在两边名称都能唯一对应时补充标签，避免同名条目互相混入标签。参见 docs/scrapers.md。
    private static void AddSourceTags(ScrapedGame[] merged, IEnumerable<ScraperSearchResult?> tagPages)
    {
        var mergedNames = merged.Select(GameNames.Keys).ToArray();
        foreach (var page in tagPages)
        {
            var candidates = (page?.Games ?? []).Select(game => (Game: game, Names: GameNames.Keys(game))).ToArray();
            for (int i = 0; i < merged.Length; i++)
            {
                var matches = candidates.Where(candidate => mergedNames[i].Overlaps(candidate.Names)).Take(2).ToArray();
                if (matches is [var (match, names)] && mergedNames.Count(names.Overlaps) == 1
                    && match.Details?.Tags is { Length: > 0 } tags && merged[i].Details is { } metadata)
                    merged[i] = merged[i] with { Details = metadata with { Tags = GameTags.Combine(metadata.Tags, tags) } };
            }
        }
    }

    public async Task<ScrapedGame> ReadDetailsAsync(ScrapedGame game, CancellationToken cancellationToken)
    {
        if (game.Details is not { } sources)
            return game;

        ScrapedGame? archive = null;
        if (sources.YmgalId is { } id)
            archive = await ymgal.ReadDetailsAsync(new ScrapedGame(ymgal.Id, id, sources.YmgalTitle ?? game.Title,
                ChineseTitle: game.ChineseTitle, Rating: sources.YmgalRating), cancellationToken).ConfigureAwait(false);

        // 角色优先级 YMGal > Bangumi > VNDB，同名以前者为准。
        var characters = archive?.Details?.Characters ?? [];
        if (sources.BangumiId is { } bangumiId)
            characters = MergeCharacters(characters, await ReadBangumiCharactersAsync(bangumiId, cancellationToken)
                .ConfigureAwait(false));
        if (sources.VndbId is { } vndbId)
            characters = MergeCharacters(characters, await ReadVndbCharactersAsync(vndbId, cancellationToken)
                .ConfigureAwait(false));

        return game with
        {
            ChineseTitle = archive?.ChineseTitle ?? game.ChineseTitle,
            Description = archive?.Description ?? game.Description,
            Rating = CombineRating(sources.VndbRating, sources.BangumiRating, archive?.Rating),
            Details = sources with
            {
                Characters = characters,
                VoiceStaff = archive?.Details?.VoiceStaff ?? sources.VoiceStaff,
                Tags = GameTags.Combine(sources.Tags, archive?.Details?.Tags),
                YmgalRating = archive?.Rating ?? sources.YmgalRating
            }
        };
    }

    private async Task<GameCharacter[]> ReadBangumiCharactersAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            return await bangumi.ReadCharactersAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsSourceError(error))
        {
            Trace.TraceWarning($"Bangumi · 角色信息: {error.Message}");
            return [];
        }
    }

    private async Task<GameCharacter[]> ReadVndbCharactersAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            return await vndb.ReadCharactersAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsSourceError(error))
        {
            Trace.TraceWarning($"VNDB · 角色信息: {error.Message}");
            return [];
        }
    }

    private static GameCharacter[] MergeCharacters(GameCharacter[] primary, GameCharacter[] secondary)
    {
        var names = primary.Select(character => character.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. primary, .. secondary.Where(character => names.Add(character.Name))];
    }

    public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken) =>
        (address.IdnHost switch
        {
            "cdn.ymgal.games" or "store.ymgal.games" => (IMetadataScraper)ymgal,
            "lain.bgm.tv" or "api.bgm.tv" => bangumi,
            _ => vndb
        })
        .DownloadImageAsync(address, original, cancellationToken);

    public async Task<ScrapedGame> FindMissingCoverAsync(ScrapedGame game, CancellationToken cancellationToken)
    {
        if (HasCover(game) || game.Details is not { } details
            || (details.AlternateCoverThumbnail ?? details.AlternateCoverOriginal) is not null)
            return game;

        var matchesBySource = await Task.WhenAll(FindCoverAsync(vndb, details.VndbId),
            FindCoverAsync(bangumi, details.BangumiId)).ConfigureAwait(false);
        var vn = matchesBySource[0];
        var bgm = matchesBySource[1];
        var cover = vn ?? bgm;
        if (cover is null)
            return game;

        return game with
        {
            CoverThumbnail = cover.CoverThumbnail,
            CoverOriginal = cover.CoverOriginal,
            Details = details with
            {
                // Keep the ids we just matched by title. Without them the game ends up with a VNDB
                // cover but no VNDB identity, and the artwork download silently never starts.
                VndbId = details.VndbId ?? vn?.Id,
                BangumiId = details.BangumiId ?? bgm?.Id,
                AlternateCoverThumbnail = vn is not null ? bgm?.CoverThumbnail : null,
                AlternateCoverOriginal = vn is not null ? bgm?.CoverOriginal : null
            }
        };

        async Task<ScrapedGame?> FindCoverAsync(IMetadataScraper source, string? id)
        {
            try
            {
                if (id is not null && source is IMetadataScraperWithDetails withDetails)
                {
                    var archive = await withDetails.ReadDetailsAsync(new ScrapedGame(source.Id, id, game.Title), cancellationToken)
                        .ConfigureAwait(false);
                    return HasCover(archive) ? archive : null;
                }

                string query = string.IsNullOrWhiteSpace(game.OriginalTitle) ? game.Title : game.OriginalTitle;
                var names = GameNames.Keys(game);
                var page = await source.SearchAsync(query, cancellationToken).ConfigureAwait(false);
                var exact = page.Games.Where(candidate => id is null ? names.Overlaps(GameNames.Keys(candidate)) : candidate.Id == id)
                    .DistinctBy(candidate => candidate.Id).Take(2).ToArray();
                return exact is [var match] && HasCover(match) ? match : null;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsSourceError(error))
            {
                Trace.TraceWarning($"{source.Name} · {game.Title}: {error.Message}");
                return null;
            }
        }
    }

    private static bool HasCover(ScrapedGame game) => (game.CoverThumbnail ?? game.CoverOriginal) is not null;

    private ScrapedGame Merge(List<ScrapedGame> games)
    {
        var vn = games.Find(game => game.SourceId == vndb.Id);
        var ym = games.Find(game => game.SourceId == ymgal.Id);
        var bgm = games.Find(game => game.SourceId == bangumi.Id);
        var primary = games[0];
        bool vndbHasCover = vn is not null && HasCover(vn);
        var cover = vndbHasCover ? vn : bgm;
        string? originalTitle = vn?.OriginalTitle ?? vn?.Title ?? ym?.OriginalTitle ?? bgm?.OriginalTitle;
        return new ScrapedGame(Id, $"{primary.SourceId}:{primary.Id}", vn?.Title ?? primary.Title,
            originalTitle, ym?.ChineseTitle ?? vn?.ChineseTitle ?? bgm?.ChineseTitle,
            vn?.Developer ?? ym?.Developer ?? bgm?.Developer, vn?.ReleaseDate ?? ym?.ReleaseDate ?? bgm?.ReleaseDate,
            CombineRating(vn?.Rating, bgm?.Rating, ym?.Rating), ym?.Description ?? bgm?.Description ?? vn?.Description,
            cover?.CoverThumbnail, cover?.CoverOriginal,
            new ScrapedGameDetails(Tags: GameTags.Combine(bgm?.Details?.Tags, vn?.Details?.Tags), LengthMinutes: vn?.Details?.LengthMinutes,
                VndbId: vn?.Id, YmgalId: ym?.Id, BangumiId: bgm?.Id, YmgalTitle: ym?.Title,
                VndbRating: vn?.Rating, BangumiRating: bgm?.Rating, YmgalRating: ym?.Rating,
                AlternateCoverThumbnail: vndbHasCover ? bgm?.CoverThumbnail : null,
                AlternateCoverOriginal: vndbHasCover ? bgm?.CoverOriginal : null,
                Aliases: [.. games.SelectMany(GameNames.Keys).Distinct(StringComparer.OrdinalIgnoreCase)]));
    }

    private static double? CombineRating(double? vn, double? bgm, double? ym) =>
        vn is { } first && bgm is { } second ? (first + second) / 2 : vn ?? bgm ?? ym;

    private static bool IsSourceError(Exception error) =>
        error is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException;
}
