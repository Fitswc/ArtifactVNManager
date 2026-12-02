using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

public sealed partial class GameScanRow(GameScanCandidate candidate) : ObservableObject
{
    public GameScanCandidate Candidate { get; } = candidate;
    public bool CanImport => !Candidate.IsAlreadyInLibrary;
    public string ExecutableName => Path.GetFileName(Candidate.ExecutablePath);
    public string Engine => Candidate.Engine ?? "未知";
    public string Status => Candidate.IsAlreadyInLibrary ? "已入库" : Candidate.IsLikelyJapanese ? "疑似日文" : "";

    [ObservableProperty] public partial bool IsSelected { get; set; } = candidate.IsSuggested;
}

internal sealed record GameScanFolder(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
}
