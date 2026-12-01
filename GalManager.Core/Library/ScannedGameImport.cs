namespace GalManager.Core.Library;

public sealed record ScannedGameImport(GameScanCandidate Candidate, ScrapedGame? Metadata = null, byte[]? Cover = null);
