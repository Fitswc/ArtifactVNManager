namespace ArtifactVNManager.Core.Library;

public sealed record LibraryGame(
    string Id,
    string Title,
    string? OriginalTitle,
    string? TranslatedTitle,
    string? Developer,
    string? ReleaseDate,
    double? Rating,
    string? CoverPath,
    string? BannerPath,
    string? InstallDirectory,
    string? ExecutablePath,
    string? LaunchArguments,
    string LocalStatus,
    long PlaytimeSeconds,
    string[] Tags,
    string Status = "want_to_play",
    string? CreatedAt = null,
    string? VndbId = null,
    string? ExternalSource = null,
    string? ExternalId = null);
