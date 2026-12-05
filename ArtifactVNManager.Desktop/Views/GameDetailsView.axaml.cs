using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

//TODO: 修改Details页面的Option Buttons 布局

public partial class GameDetailsView : UserControl
{
    private const double CollapsedDescriptionHeight = 310;

    private readonly ArtworkCache _portraitPreviews = new(capacity: 48, maxCachedPixels: 256_000);
    private GameDetailsViewModel? _model;
    private bool _descriptionExpanded;

    public GameDetailsView()
    {
        InitializeComponent();
        CharacterCards.SetValue(RemoteArtworkThumbnail.PreviewCacheProperty, _portraitPreviews);
        DescriptionClamp.MaxHeight = CollapsedDescriptionHeight;
        SizeChanged += (_, _) => MoveContentToTwentyPercent();
        DescriptionClamp.SizeChanged += (_, _) => UpdateDescriptionOverflow();
        DescriptionContent.SizeChanged += (_, _) => UpdateDescriptionOverflow();
        Loaded += (_, _) =>
        {
            BackToLibrary.Focus();
            UpdateDescriptionOverflow();
        };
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

    // 封面与内容位于窗口高度的 10% 处。
    private void MoveContentToTwentyPercent()
    {
        if (Bounds.Height <= 0)
            return;
        DetailContentRow.Margin = new Thickness(28, Bounds.Height * 0.1, 36, 14);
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

        _descriptionExpanded = false;
        DescriptionClamp.MaxHeight = CollapsedDescriptionHeight;
        DescriptionExpandButton.Content = "展开";
        DescriptionExpandRow.IsVisible = false;
        Dispatcher.UIThread.Post(UpdateDescriptionOverflow, DispatcherPriority.Loaded);
    }

    private void OnDetailsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GameDetailsViewModel.Card))
            return;

        if (DetailPoster.FilePath is { } path && path == _model?.Card.CoverPath)
            DetailPoster.Reload();
    }

    private void ToggleDescriptionExpansion(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _descriptionExpanded = !_descriptionExpanded;
        DescriptionClamp.MaxHeight = _descriptionExpanded ? double.PositiveInfinity : CollapsedDescriptionHeight;
        DetailDescription.MaxHeight = double.PositiveInfinity;
        DescriptionExpandButton.Content = _descriptionExpanded ? "收起" : "展开";
        if (!_descriptionExpanded)
            UpdateDescriptionOverflow();
    }

    // 折叠高度只约束简介本身；标签行在展开按钮下方，不参与预算。
    private void UpdateDescriptionOverflow()
    {
        if (_descriptionExpanded)
            return;

        double width = DescriptionContent.Bounds.Width;
        if (width <= 0)
            return;

        DetailDescription.MaxHeight = double.PositiveInfinity;
        DetailDescription.Measure(new Size(width, double.PositiveInfinity));
        bool overflow = DetailDescription.DesiredSize.Height > CollapsedDescriptionHeight + 0.5;
        DetailDescription.MaxHeight = overflow ? CollapsedDescriptionHeight : double.PositiveInfinity;
        DescriptionExpandRow.IsVisible = overflow;
    }
}
