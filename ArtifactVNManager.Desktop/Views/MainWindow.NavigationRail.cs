using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class MainWindow
{
    private MainViewModel? _railNavigationModel;
    private bool _railScrollHooked;
    private bool _railSyncPending;

    /// <summary>
    /// Keeps the rail bar on the active row for page switches that do not go through the list
    /// (opening a game, closing settings, plugins changing pages).
    /// </summary>
    private void ObserveNavigationRail(MainViewModel? model)
    {
        if (_railNavigationModel is { } previous)
            previous.PropertyChanged -= OnRailNavigationChanged;

        _railNavigationModel = model;
        if (model is not null)
            model.PropertyChanged += OnRailNavigationChanged;
    }

    private void OnRailNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsSettings) or nameof(MainViewModel.SelectedPage))
            RequestRailSync(animated: true);
    }

    private void HandleRailSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        RequestRailSync(animated: true);

    private void HandleRailHostSizeChanged(object? sender, SizeChangedEventArgs e) =>
        SyncRailIndicator(animated: false);

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!_railScrollHooked)
        {
            // Keep the bar on its row when a long plugin list scrolls underneath it.
            NavigationRailList.AddHandler(ScrollViewer.ScrollChangedEvent, HandleRailScroll);
            _railScrollHooked = true;
        }

        RequestRailSync(animated: false);
    }

    private void HandleRailScroll(object? sender, ScrollChangedEventArgs e) => SyncRailIndicator(animated: false);

    // The row is already laid out in almost every case, so move the bar in the same turn as the
    // click instead of waiting behind whatever else that navigation queues up. Only a row that has
    // not been realized yet needs the retry after layout.
    private void RequestRailSync(bool animated)
    {
        if (SyncRailIndicator(animated) || _railSyncPending)
            return;

        _railSyncPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _railSyncPending = false;
            SyncRailIndicator(animated);
        }, DispatcherPriority.Loaded);
    }

    private bool SyncRailIndicator(bool animated)
    {
        if (DataContext is not MainViewModel model)
            return false;

        Control? selected = model.IsSettings
            ? SettingsRailItem
            : NavigationRailList.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .FirstOrDefault(item => Equals(item.DataContext, model.SelectedNavigation));

        if (selected is not { } target || target.Bounds.Height <= 0)
            return false;

        if (target.TranslatePoint(new Point(0, target.Bounds.Height / 2), RailIndicator) is not { } center)
            return false;

        RailIndicator.MoveTo(center.Y, animated && PageAnimationsEnabled());
        RailIndicator.Opacity = 1;
        return true;
    }
}
