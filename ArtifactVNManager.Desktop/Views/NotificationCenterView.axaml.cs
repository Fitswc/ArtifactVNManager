using System;
using Avalonia.Controls;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class NotificationCenterView : UserControl
{
    public NotificationCenterView() => InitializeComponent();

    private void OnNotificationFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel model)
            model.MarkNotificationsRead();
    }
}
