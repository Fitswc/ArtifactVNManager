using System;

namespace ArtifactVNManager.Core.Library;

public sealed record VndbGame(
    string Id,
    string Title,
    string? OriginalTitle,
    string? ChineseTitle,
    string? Developer,
    string? ReleaseDate,
    double? Rating,
    string? Description,
    Uri? CoverThumbnail = null,
    Uri? CoverOriginal = null,
    ScrapedGameDetails? Details = null);

public sealed record VndbPlayState(string? Status, double? Rating);
