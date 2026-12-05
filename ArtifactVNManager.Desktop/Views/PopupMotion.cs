using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace ArtifactVNManager.Views;

internal sealed class PopupMotion : IDisposable
{
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(83);
    private static readonly TimeSpan EntranceDuration = TimeSpan.FromMilliseconds(167);
    private const double EntranceDistance = 6;

    private readonly Popup _popup;
    private CancellationTokenSource? _animation;
    private bool _exiting;
    private bool _closingImmediately;

    public PopupMotion(Popup popup)
    {
        _popup = popup;
        popup.Opened += Opened;
        popup.Closed += Closed;
    }

    private async void Opened(object? sender, EventArgs e)
    {
        if (!MainWindow.PageAnimationsEnabled() || GetSurface(_popup) is not { } surface)
            return;

        using var animation = StartAnimation();
        double opacity = surface.Opacity;
        surface.Opacity = 0;
        try
        {
            await Task.WhenAll(FadeAsync(surface, 0, opacity, animation.Token), SlideAsync(surface, animation.Token));
        }
        catch (Exception error)
        {
            Trace.TraceWarning($"弹出层入场动画未完成。{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_animation, animation))
            {
                _animation = null;
                surface.Opacity = opacity;
            }
        }
    }

    internal async void Closing(object? sender, CancelEventArgs e)
    {
        if (e.Cancel || _closingImmediately || !MainWindow.PageAnimationsEnabled()
            || TopLevel.GetTopLevel(_popup.PlacementTarget) is null or Window { IsActive: false }
            || GetSurface(_popup) is not { } surface)
            return;

        e.Cancel = true;
        if (_exiting)
            return;

        _exiting = true;
        var surfaces = _popup.OpenedPopups.Select(GetSurface).OfType<Control>().Prepend(surface)
            .Select(host => (Host: host, host.Opacity, host.IsHitTestVisible)).ToArray();
        using var animation = StartAnimation();
        foreach (var (host, opacity, _) in surfaces)
        {
            host.Opacity = opacity;
            host.IsHitTestVisible = false;
            host.AddHandler(InputElement.KeyDownEvent, SuppressKey, RoutingStrategies.Tunnel);
            host.AddHandler(InputElement.KeyUpEvent, SuppressKey, RoutingStrategies.Tunnel);
        }

        try
        {
            await Task.WhenAll(surfaces.Select(entry => FadeAsync(entry.Host, entry.Opacity, 0, animation.Token)));
        }
        catch (Exception error)
        {
            Trace.TraceWarning($"Popup层退场动画未完成。{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_animation, animation))
            {
                _animation = null;
                CloseImmediately();
            }
            foreach (var (host, _, isHitTestVisible) in surfaces)
            {
                host.RemoveHandler(InputElement.KeyDownEvent, SuppressKey);
                host.RemoveHandler(InputElement.KeyUpEvent, SuppressKey);
                host.IsHitTestVisible = isHitTestVisible;
                host.ClearValue(Visual.OpacityProperty);
            }
        }
    }

    internal void CloseImmediately()
    {
        _closingImmediately = true;
        try
        {
            _popup.Close();
        }
        finally
        {
            _closingImmediately = false;
            _exiting = false;
        }
    }

    private void Closed(object? sender, EventArgs e)
    {
        _exiting = false;
        CancelAnimation();
    }

    private CancellationTokenSource StartAnimation()
    {
        CancelAnimation();
        return _animation = new CancellationTokenSource();
    }

    private void CancelAnimation()
    {
        var animation = _animation;
        _animation = null;
        animation?.Cancel();
    }

    private static OverlayPopupHost? GetSurface(Popup popup) => popup.Child?.FindAncestorOfType<OverlayPopupHost>();

    private Vector EntranceOffset(Control surface)
    {
        if (_popup.Placement != PlacementMode.Pointer && _popup.PlacementTarget is { } target
            && target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), surface) is { } anchor)
        {
            if (anchor.Y > surface.Bounds.Height)
                return new Vector(0, EntranceDistance);
            if (anchor.Y >= 0 && (anchor.X < 0 || anchor.X > surface.Bounds.Width))
                return new Vector(anchor.X < 0 ? -EntranceDistance : EntranceDistance, 0);
        }

        return new Vector(0, -EntranceDistance);
    }

    private Task SlideAsync(Control surface, CancellationToken token)
    {
        Vector offset = EntranceOffset(surface);
        return new Animation
        {
            Duration = EntranceDuration,
            Easing = new SplineEasing(0, 0, 0, 1),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0), Setters =
                    {
                        new Setter(TranslateTransform.XProperty, offset.X),
                        new Setter(TranslateTransform.YProperty, offset.Y)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1), Setters =
                    {
                        new Setter(TranslateTransform.XProperty, 0d),
                        new Setter(TranslateTransform.YProperty, 0d)
                    }
                }
            }
        }.RunAsync(surface, token);
    }

    private static Task FadeAsync(Control surface, double start, double end, CancellationToken token) => new Animation
    {
        Duration = FadeDuration,
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, start) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, end) } }
        }
    }.RunAsync(surface, token);

    private static void SuppressKey(object? sender, KeyEventArgs e) => e.Handled = true;

    public void Dispose()
    {
        _popup.Opened -= Opened;
        _popup.Closed -= Closed;
        if (_exiting)
            CloseImmediately();
        CancelAnimation();
        GetSurface(_popup)?.ClearValue(Visual.OpacityProperty);
    }
}
