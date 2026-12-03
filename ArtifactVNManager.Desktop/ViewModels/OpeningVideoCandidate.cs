using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.ViewModels;

internal sealed class OpeningVideoCandidate(OpeningVideo video) : ObservableObject
{
    private bool _isChosen;

    public OpeningVideo Video { get; } = video;
    public bool IsChosen
    {
        get => _isChosen;
        set => SetProperty(ref _isChosen, value);
    }
}
