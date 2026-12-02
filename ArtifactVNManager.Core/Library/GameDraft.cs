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
        new(metadata?.ChineseTitle ?? metadata?.Title ?? fallbackTitle, metadata?.OriginalTitle, metadata?.ChineseTitle,
            metadata?.Developer, metadata?.ReleaseDate, metadata?.Rating, InstallDirectory: installDirectory,
            ExecutablePath: executablePath, MetadataLanguage: metadataLanguage);
}
