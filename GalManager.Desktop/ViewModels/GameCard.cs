using System;
using System.Globalization;
using System.IO;
using System.Linq;
using GalManager.Core.Library;

namespace GalManager.ViewModels;

public sealed class GameCard(LibraryGame game)
{
    public LibraryGame Game { get; } = game;
    public string Title => Game.Title;
    public string? CoverPath => Game.CoverPath;
    public string? HeroPath => Game.BannerPath ?? Game.CoverPath;
    public string Metadata => string.Join("  ·  ", new[] { Game.Developer, ReleaseYear }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
    public string? Rating => Game.Rating?.ToString("0.0", CultureInfo.CurrentCulture);
    public string? Playtime => Game.PlaytimeSeconds > 0
        ? $"{Game.PlaytimeSeconds / 3600}:{Game.PlaytimeSeconds / 60 % 60:00}" : null;
    public string[] Tags { get; } = game.Tags.Take(8).ToArray();
    public string Installation => Game.LocalStatus switch
    {
        "installed" => "已安装",
        "missing_path" => "路径失效",
        _ => "未安装"
    };

    private string? ReleaseYear => DateOnly.TryParseExact(Game.ReleaseDate, "yyyy-MM-dd",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        ? date.Year.ToString(CultureInfo.InvariantCulture) : null;

    public bool CanLaunch => Game.LocalStatus == "installed"
        && Game.ExecutablePath is { Length: > 0 } path && Path.IsPathFullyQualified(path)
        && (OperatingSystem.IsWindows() == string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase));

    public bool Matches(string search) => new[] { Game.Title, Game.OriginalTitle, Game.TranslatedTitle, Game.Developer }
        .Concat(Game.Tags).Any(text => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
}
