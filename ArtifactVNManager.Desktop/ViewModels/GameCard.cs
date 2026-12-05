using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

public sealed class GameCard(LibraryGame game) : ObservableObject
{
    public LibraryGame Game { get; private set; } = game;
    public string Title => Game.Title;
    public string? CoverPath => Game.CoverPath;
    internal (string? Path, bool IsComplete)? VndbHomeArtwork { get; private set; }

    internal void ApplyVndbArtwork(LocalVndbArtwork artwork) =>
        VndbHomeArtwork = (artwork.Home, artwork.IsComplete);

    public string PlayStatus => PlayState.Options.FirstOrDefault(state => state.Id == Game.Status)?.Label ?? Game.Status;
    public bool IsNonLocal => IsNonLocalGame(Game);

    /// <summary>List view shows this as a column, so the cover badge toggle is redundant there.</summary>
    public string LocalPresence => IsNonLocal ? "非本地" : "本地";
    public bool HasMissingPath => Game.LocalStatus == "missing_path";

    internal static bool IsNonLocalGame(LibraryGame game) =>
        string.IsNullOrWhiteSpace(game.InstallDirectory) && string.IsNullOrWhiteSpace(game.ExecutablePath);
    public string? HeroPath => Game.BannerPath;

    public string Metadata
    {
        get
        {
            string? developer = Game.Developer;
            string? year = ReleaseYear;
            if (string.IsNullOrWhiteSpace(developer))
                return year ?? "";

            return year is null ? developer : $"{developer}  ·  {year}";
        }
    }

    public string? Rating => Game.Rating?.ToString("0.0", CultureInfo.CurrentCulture);
    public string? Developer => Game.Developer;
    public string? Playtime => Game.PlaytimeSeconds > 0
        ? $"{Game.PlaytimeSeconds / 3600}:{Game.PlaytimeSeconds / 60 % 60:00}" : null;
    public string RecordedPlaytime => Game.PlaytimeSeconds switch
    {
        <= 0 => "0 分钟",
        < 60 => $"{Game.PlaytimeSeconds} 秒",
        < 3600 => $"{Game.PlaytimeSeconds / 60} 分钟",
        _ => $"{Game.PlaytimeSeconds / 3600} 小时 {Game.PlaytimeSeconds / 60 % 60} 分钟"
    };
    public string[] Tags { get; } = game.Tags.Take(8).ToArray();
    public string Installation => Game.LocalStatus switch
    {
        "installed" => "已安装",
        "missing_path" => "路径失效",
        _ => "未安装"
    };

    public bool NotInstalled => Game.LocalStatus is not ("installed" or "missing_path");

    private string? ReleaseYear => GameReleaseDate.GetYear(Game.ReleaseDate)?.ToString(CultureInfo.InvariantCulture);

    public bool CanLaunch => Game.LocalStatus == "installed"
        && Game.ExecutablePath is { Length: > 0 } path && Path.IsPathFullyQualified(path)
        && (OperatingSystem.IsWindows() == string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase));

    public bool Matches(string search) => new[] { Game.Title, Game.OriginalTitle, Game.TranslatedTitle, Game.Developer }
        .Concat(Game.Tags).Any(text => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

    internal void ApplyPlaytime(long seconds)
    {
        Game = Game with { PlaytimeSeconds = seconds };
        OnPropertyChanged(nameof(Game));
        OnPropertyChanged(nameof(Playtime));
        OnPropertyChanged(nameof(RecordedPlaytime));
    }

    internal void ApplyPlayState(string status, double? rating)
    {
        bool statusChanged = Game.Status != status;
        bool ratingChanged = !Nullable.Equals(Game.Rating, rating);
        if (!statusChanged && !ratingChanged)
            return;

        Game = Game with { Status = status, Rating = rating };
        OnPropertyChanged(nameof(Game));
        if (statusChanged)
            OnPropertyChanged(nameof(PlayStatus));
        if (ratingChanged)
            OnPropertyChanged(nameof(Rating));
    }
}

internal sealed record PlayState(string Id, string Label)
{
    public static IReadOnlyList<PlayState> Options { get; } =
    [
        new("want_to_play", "想玩"), new("playing", "在玩"), new("completed", "已通关"),
        new("on_hold", "搁置"), new("dropped", "弃坑")
    ];

    public override string ToString() => Label;
}
