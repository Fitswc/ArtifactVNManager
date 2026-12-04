using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class GameDetailsView : UserControl
{
    private readonly ArtworkCache _portraitPreviews = new(capacity: 48, maxCachedPixels: 256_000);
    private GameDetailsViewModel? _model;

    public GameDetailsView()
    {
        InitializeComponent();
        CharacterCards.SetValue(RemoteArtworkThumbnail.PreviewCacheProperty, _portraitPreviews);
        Loaded += (_, _) => BackToLibrary.Focus();
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree())
                BindDetails(DataContext as GameDetailsViewModel);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindDetails(DataContext as GameDetailsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BindDetails(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void BindDetails(GameDetailsViewModel? model)
    {
        if (_model == model)
            return;
        _portraitPreviews.Clear();
        if (_model is not null)
            _model.PropertyChanged -= OnDetailsPropertyChanged;
        _model = model;
        if (_model is not null)
            _model.PropertyChanged += OnDetailsPropertyChanged;
    }

    private void OnDetailsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GameDetailsViewModel.Card))
            return;

        if (DetailPoster.FilePath is { } path && path == _model?.Card.CoverPath)
            DetailPoster.Reload();
    }
}
