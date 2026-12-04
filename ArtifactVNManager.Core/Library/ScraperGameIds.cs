namespace ArtifactVNManager.Core.Library;

public readonly record struct ScraperGameIds(string? VndbId = null, string? YmgalId = null, string? BangumiId = null)
{
    public bool IsEmpty => VndbId is null && YmgalId is null && BangumiId is null;

    public static ScraperGameIds From(ScrapedGame game) => From(game.SourceId, game.Id, game.Details);

    public static ScraperGameIds From(string? source, string? id, ScrapedGameDetails? details)
    {
        if (source == "mixed" && id is not null && id.IndexOf(':') is var separator and > 0)
        {
            source = id[..separator];
            id = id[(separator + 1)..];
        }

        return new ScraperGameIds(
            (source == "vndb" ? Clean(id) : null) ?? Clean(details?.VndbId),
            (source == "ymgal" ? Clean(id) : null) ?? Clean(details?.YmgalId),
            (source == "bangumi" ? Clean(id) : null) ?? Clean(details?.BangumiId));
    }

    public ScraperGameIds WithFallback(ScraperGameIds fallback) =>
        new(VndbId ?? fallback.VndbId, YmgalId ?? fallback.YmgalId, BangumiId ?? fallback.BangumiId);

    public ScrapedGameDetails ApplyTo(ScrapedGameDetails? details) => (details ?? new ScrapedGameDetails()) with
    {
        VndbId = VndbId,
        YmgalId = YmgalId,
        BangumiId = BangumiId
    };

    private static string? Clean(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim();
}
