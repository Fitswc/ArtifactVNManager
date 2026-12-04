namespace ArtifactVNManager.Core.Library;

public sealed record GamePresentation(
    string? Description = null,
    string? HomeDetails = null,
    string? BackdropPath = null,
    string? OpeningVideoPath = null,
    GameCharacter[]? Characters = null);
