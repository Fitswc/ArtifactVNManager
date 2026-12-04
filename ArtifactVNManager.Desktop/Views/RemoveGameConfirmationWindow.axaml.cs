using System;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;

namespace ArtifactVNManager.Views;

public partial class RemoveGameConfirmationWindow : Window
{
    public RemoveGameConfirmationWindow() => InitializeComponent();

    internal RemoveGameConfirmationWindow(string subject) : this()
    {
        RemovalMessage.Text = $"将移除{subject}，并删除对应的应用数据文件夹。文件夹之外的游戏文件和游玩记录会保留。";
        if (!MainWindow.PageAnimationsEnabled())
            return;

        DialogSurface.Opacity = 0;
        DialogSurface.RenderTransform = TransformOperations.Parse("scale(0.97)");

        var duration = TimeSpan.FromMilliseconds(200);
        var easing = new SplineEasing(0, 0, 0);
        DialogSurface.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = duration, Easing = easing }
        ];
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        DialogSurface.Opacity = 1;
        DialogSurface.RenderTransform = TransformOperations.Identity;
        CancelButton.Focus();
    }

    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}
