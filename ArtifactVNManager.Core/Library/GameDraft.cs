namespace ArtifactVNManager.Core.Library;

public sealed record GameDraft(
    string Title,
    string? OriginalTitle = null,
    string? TranslatedTitle = null,
    string? Developer = null,
    string? ReleaseDate = null,
    double? Rating = null,
    string? CoverPath = null,
    string? BannerPath = null,
    string? InstallDirectory = null,
    string? ExecutablePath = null,
    string? LaunchArguments = null,
    string Status = "want_to_play",
    string? WalkthroughPath = null,
    string? MonitoredProcessName = null,
    string? MetadataLanguage = null)
{
    public static GameDraft ForImport(string fallbackTitle, ScrapedGame? metadata, string? installDirectory,
        string? executablePath, string? metadataLanguage = null) =>
        new(
            Title: metadata?.ChineseTitle ?? metadata?.Title ?? fallbackTitle,
            OriginalTitle: metadata?.OriginalTitle,
            TranslatedTitle: metadata?.ChineseTitle,
            Developer: metadata?.Developer,
            ReleaseDate: metadata?.ReleaseDate,
            Rating: metadata?.Rating,
            InstallDirectory: installDirectory,
            ExecutablePath: executablePath,
            MetadataLanguage: metadataLanguage);
}
