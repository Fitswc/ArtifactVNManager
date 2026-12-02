using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

internal sealed partial class BatchMatchRow(GameScanCandidate candidate) : ObservableObject
{
    public GameScanCandidate Candidate { get; } = candidate;
    public string Title => Candidate.Title;
    public string ExecutablePath => Candidate.ExecutablePath;

    public string Query { get; set; } = candidate.Title;
    public IReadOnlyList<ScraperSearchRow> Results { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial ScraperSearchRow? Match { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial string? SearchSummary { get; set; }

    public string Status => Match is { } match ? $"已匹配 · {match.Title}" : SearchSummary ?? "待搜索";

    partial void OnMatchChanged(ScraperSearchRow? oldValue, ScraperSearchRow? newValue)
    {
        if (oldValue is not null)
            oldValue.IsBatchMatch = false;
        if (newValue is not null)
            newValue.IsBatchMatch = true;
    }

    public void ClearSearch()
    {
        Results = [];
        SearchSummary = null;
    }
}
