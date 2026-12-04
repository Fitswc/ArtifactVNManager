namespace ArtifactVNManager.Core.Library;

// 只有 metadata 里 presentationReplacement 标记为 true 的字段才会写值，其余保持 null。
public sealed record GamePresentation(
    string? Description = null,
    string? HomeDetails = null,
    string? BackdropPath = null,
    string? OpeningVideoPath = null,
    GameCharacter[]? Characters = null,
    string[]? AdditionalBackdropPaths = null,
    bool HideBannerBackdrop = false,
    string? Title = null,
    string? OriginalTitle = null,
    string? TranslatedTitle = null,
    string? Developer = null,
    string? ReleaseDate = null,
    double? Rating = null,
    string? CoverPath = null,
    string? BannerPath = null);
