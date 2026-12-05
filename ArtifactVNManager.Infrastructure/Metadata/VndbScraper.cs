using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Infrastructure.Metadata;

public sealed class VndbScraper(VndbClient client) : IMetadataScraperWithDetails
{
    public string Id => "vndb";
    public string Name => "VNDB";

    public async Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken)
    {
        var result = await client.SearchAsync(title, cancellationToken).ConfigureAwait(false);
        return new(result.Games.Select(ScrapedGame.FromVndb).ToArray(), result.More);
    }

    public Task<VndbPlayState?> ReadPlayStateAsync(string gameId, string token, CancellationToken cancellationToken) =>
        client.ReadPlayStateAsync(gameId, token, cancellationToken);

    // Steam links usually live on a release row, not on the VN entry itself.
    public Task<string?> FindSteamAppIdAsync(string vnId, CancellationToken cancellationToken) =>
        client.FindSteamAppIdAsync(vnId, cancellationToken);

    public Task<bool> HasSteamReleaseAsync(string gameId, CancellationToken cancellationToken) =>
        client.HasSteamReleaseAsync(gameId, cancellationToken);

    public Task<VndbArtworkGallery> GetGalleryAsync(ScrapedGame game, CancellationToken cancellationToken) =>
        client.GetGalleryAsync(game.Id, game.CoverThumbnail, cancellationToken);

    public Task<GameCharacter[]> ReadCharactersAsync(string vnId, CancellationToken cancellationToken) =>
        client.ReadCharactersAsync(vnId, cancellationToken);

    public async Task<ScrapedGame> ReadDetailsAsync(ScrapedGame game, CancellationToken cancellationToken)
    {
        var characters = await client.ReadCharactersAsync(game.Id, cancellationToken).ConfigureAwait(false);
        return game with
        {
            Details = (game.Details ?? new ScrapedGameDetails()) with
            {
                Characters = characters,
                VndbId = game.Id
            }
        };
    }

    public Task<VndbArtworkGallery> GetSafeGalleryAsync(string gameId, CancellationToken cancellationToken) =>
        client.GetSafeGalleryAsync(gameId, cancellationToken);

    public Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken) =>
        original ? client.DownloadOriginalAsync(address, cancellationToken)
            : client.DownloadCoverAsync(address, cancellationToken);
}
