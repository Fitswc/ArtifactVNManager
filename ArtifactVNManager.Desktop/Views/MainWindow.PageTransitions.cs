using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Threading;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class MainWindow
{
    private const uint GetClientAreaAnimation = 0x1042;

    // Fluent 2 durationSlow.
    private readonly CrossFade _pageEntrance = new(TimeSpan.FromMilliseconds(300))
    {
        FadeInEasing = new SplineEasing(0, 0, 0),
        FillMode = FillMode.None
    };

    private MainViewModel? _navigationModel;
    private CancellationTokenSource? _pageTransition;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        ObserveNavigation(DataContext as MainViewModel);
    }

    protected override void OnClosed(EventArgs e)
    {
        _navigationModel?.GameDetails?.ReleaseBackdrop();
        _navigationModel?.ReleaseDetailArtwork();
        ObserveNavigation(null);
        base.OnClosed(e);
    }

    private void ObserveNavigation(MainViewModel? model)
    {
        if (_navigationModel is { } previous)
            previous.PropertyChanged -= OnNavigationChanged;

        _pageTransition?.Cancel();
        _navigationModel = model;
        ObserveNavigationRail(model);
        if (model is not null)
            model.PropertyChanged += OnNavigationChanged;
        UpdateOpeningVideoWatcher();
    }

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HomeOpeningVideoPath))
            UpdateOpeningVideoWatcher();

        if (!IsVisible || e.PropertyName != nameof(MainViewModel.CurrentPage))
            return;

        _pageTransition?.Cancel();
        var request = new CancellationTokenSource();
        _pageTransition = request;
        _ = AnimateIncomingPageAsync(request);
    }

    private async Task AnimateIncomingPageAsync(CancellationTokenSource request)
    {
        try
        {
            // Let the content presenter apply the current page before starting its entrance.
            await Dispatcher.Yield(DispatcherPriority.Normal);
            if (request.IsCancellationRequested || !IsVisible || !PageAnimationsEnabled())
                return;

            await _pageEntrance.Start(null, PageContentHost, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_pageTransition, request))
                _pageTransition = null;
            request.Dispose();
        }
    }

    internal static bool PageAnimationsEnabled() => !OperatingSystem.IsWindows()
        || !SystemParametersInfoW(GetClientAreaAnimation, 0, out bool enabled, 0) || enabled;

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
}
