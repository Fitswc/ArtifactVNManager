using System;

namespace ArtifactVNManager.Core.Library;

public sealed record ScrapedGame(
    string SourceId,
    string Id,
    string Title,
    string? OriginalTitle = null,
    string? ChineseTitle = null,
    string? Developer = null,
    string? ReleaseDate = null,
    double? Rating = null,
    string? Description = null,
    Uri? CoverThumbnail = null,
    Uri? CoverOriginal = null,
    ScrapedGameDetails? Details = null)
{
    private const string VndbSourceId = "vndb";

    /// <summary>用于关联 VNDB 记录。混合来源的条目 ID 带有来源前缀，关联时应使用此属性。</summary>
    public string? VndbId => SourceId == VndbSourceId ? Id : Details?.VndbId;

    public static ScrapedGame FromVndb(VndbGame game) => new(VndbSourceId, game.Id, game.Title, game.OriginalTitle,
        game.ChineseTitle, game.Developer, game.ReleaseDate, game.Rating, game.Description,
        game.CoverThumbnail, game.CoverOriginal, game.Details);

    public VndbGame ToVndbGame() => new(Id, Title, OriginalTitle, ChineseTitle, Developer, ReleaseDate, Rating,
        Description, CoverThumbnail, CoverOriginal, Details);
}

public sealed record ScrapedGameDetails(
    string[]? Tags = null,
    int? LengthMinutes = null,
    GameCharacter[]? Characters = null,
    string[]? VoiceStaff = null,
    string? VndbId = null,
    string? YmgalId = null,
    string? BangumiId = null,
    string? YmgalTitle = null,
    double? VndbRating = null,
    double? BangumiRating = null,
    double? YmgalRating = null,
    Uri? AlternateCoverThumbnail = null,
    Uri? AlternateCoverOriginal = null,
    string[]? Aliases = null,
    string? SteamAppId = null);

public sealed record GameCharacter(
    string Name,
    string? VoiceActor,
    long? Id = null,
    long? VoiceActorId = null,
    int? Position = null,
    Uri? Image = null,
    string? LocalImagePath = null);
