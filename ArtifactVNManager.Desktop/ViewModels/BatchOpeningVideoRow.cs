using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.ViewModels;

internal sealed class BatchOpeningVideoRow(BatchMatchRow match) : ObservableObject
{
    internal ScrapedGame Metadata { get; } = match.Match?.Metadata ?? new ScrapedGame("local", "", match.Title);
    internal string ExecutablePath => match.ExecutablePath;
    public string Title => Metadata.ChineseTitle ?? Metadata.Title;
    public string Status => Choice?.Video is { } video ? $"已选 · {video.Title}"
        : Choice?.Steam is not null ? "已选 · Steam" : IsSkipped ? "已跳过" : "待选择";

    internal OpeningVideoChoice? Choice { get; private set; }
    internal bool IsSkipped { get; private set; }
    internal bool IsPending => Choice is null && !IsSkipped;
    internal BatchOpeningVideoSearch? Search { get; set; }
    internal bool SteamChecked { get; set; }
    internal SteamStoreClient.SteamTrailer? SteamTrailer { get; set; }

    internal void Decide(OpeningVideoChoice? choice, bool skipped)
    {
        Choice = choice;
        IsSkipped = skipped;
        OnPropertyChanged(nameof(Status));
    }
}

internal sealed record BatchOpeningVideoSearch(
    int SourceIndex,
    string Query,
    OpeningVideo[]? Results,
    OpeningVideo? SelectedVideo,
    string? Status,
    string? BlockedBilibiliQuery);
