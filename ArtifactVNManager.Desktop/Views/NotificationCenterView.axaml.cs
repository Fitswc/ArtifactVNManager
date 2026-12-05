using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class NotificationCenterView : UserControl
{
    private readonly Flyout _popUp;

    private readonly DispatcherTimer _popUpOpenTimer = new(DispatcherPriority.Background)
    {
        Interval = MainViewModel.PopUpNotifyOpenDelay
    };

    private readonly DispatcherTimer _popUpTimer = new() { Interval = MainViewModel.PopUpNotifyDuration };
    private MainViewModel? _model;
    private bool _popUpClosing;
    private bool _showAfterClose;

    public NotificationCenterView()
    {
        InitializeComponent();
        _popUp = (Flyout)FlyoutBase.GetAttachedFlyout(BackgroundStatusButton)!;
        _popUpOpenTimer.Tick += (_, _) =>
        {
            _popUpOpenTimer.Stop();
            ShowPopUp();
        };
        _popUpTimer.Tick += (_, _) => _popUp.Hide();
        _popUp.Closing += (_, _) =>
        {
            _popUpClosing = true;
            _popUpTimer.Stop();
        };
        _popUp.Closed += (_, _) =>
        {
            _popUpClosing = false;
            _popUpTimer.Stop();
            if (_showAfterClose)
            {
                _showAfterClose = false;
                _popUpOpenTimer.Start();
            }
            else
                _model?.ClearPopUpEntries();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ObserveModel(DataContext as MainViewModel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
            ObserveModel(DataContext as MainViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ObserveModel(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void ObserveModel(MainViewModel? model)
    {
        if (ReferenceEquals(_model, model))
            return;

        if (_model is not null)
        {
            _model.PopUpNotifyRequested -= OnPopUpRequested;
            _model.PropertyChanged -= OnModelPropertyChanged;
            _model.ClearPopUpEntries();
        }
        _showAfterClose = false;
        _popUpOpenTimer.Stop();
        _popUp.Hide();
        _model = model;
        if (model is not null)
        {
            model.PopUpNotifyRequested += OnPopUpRequested;
            model.PropertyChanged += OnModelPropertyChanged;
        }
    }

    private void OnPopUpRequested(object? sender, EventArgs e)
    {
        if (_popUp.IsOpen || _popUpClosing)
            ShowPopUp();
        else if (!_popUpOpenTimer.IsEnabled)
            _popUpOpenTimer.Start();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.PopUpEntries) && _model?.PopUpEntries.Count == 0)
        {
            _popUpOpenTimer.Stop();
            _popUp.Hide();
        }
    }

    private void ShowPopUp()
    {
        if (_model?.PopUpEntries is not { Count: > 0 })
            return;

        if (!IsEffectivelyVisible || BackgroundStatusButton.Flyout is Flyout { IsOpen: true })
        {
            _model.ClearPopUpEntries();
            return;
        }

        if (_popUpClosing)
        {
            _showAfterClose = true;
            return;
        }

        if (!_popUp.IsOpen)
            _popUp.ShowAt(BackgroundStatusButton);
        _popUpTimer.Stop();
        if (_popUp.IsOpen)
            _popUpTimer.Start();
    }

    private void OnNotificationFlyoutOpened(object? sender, EventArgs e)
    {
        _showAfterClose = false;
        _popUpOpenTimer.Stop();
        _popUp.Hide();
        _model?.ClearPopUpEntries();
        _model?.MarkNotificationsRead();
    }
}
