using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;

namespace ArtifactVNManager.Views;

/// <summary>
/// The accent bar of the navigation rail. Both edges follow the selected row, but the trailing edge
/// uses a gentler curve and a longer duration, so the bar stretches behind the move and settles back
/// to <see cref="RestHeight"/> once the leading edge arrives.
/// </summary>
public sealed class NavigationRailIndicator : Control
{
    // Fluent 2 durationFast + curveDecelerateMin for the leading edge, durationGentle + curveEasyEase
    // for the trailing edge. Both curves decelerate into place, so the bar never bounces; the leading
    // edge starts gently enough that the stretch grows over the first frames instead of popping.
    private static readonly TimeSpan LeadingDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan TrailingDuration = TimeSpan.FromMilliseconds(250);

    /// <summary>Centre of the edge that arrives first.</summary>
    public static readonly StyledProperty<double> LeadingEdgeProperty =
        AvaloniaProperty.Register<NavigationRailIndicator, double>(nameof(LeadingEdge));

    /// <summary>Centre of the edge that follows behind.</summary>
    public static readonly StyledProperty<double> TrailingEdgeProperty =
        AvaloniaProperty.Register<NavigationRailIndicator, double>(nameof(TrailingEdge));

    public static readonly StyledProperty<double> RestHeightProperty =
        AvaloniaProperty.Register<NavigationRailIndicator, double>(nameof(RestHeight), 16d);

    /// <summary>How far the trailing edge may lag behind the leading edge while the bar travels.</summary>
    public static readonly StyledProperty<double> MaxTrailProperty =
        AvaloniaProperty.Register<NavigationRailIndicator, double>(nameof(MaxTrail), 20d);

    public static readonly StyledProperty<double> BarThicknessProperty =
        AvaloniaProperty.Register<NavigationRailIndicator, double>(nameof(BarThickness), 3d);

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<NavigationRailIndicator, IBrush?>(nameof(Fill));

    private readonly Transitions _motion;
    private bool _hasPosition;
    private double _target = double.NaN;

    static NavigationRailIndicator() => AffectsRender<NavigationRailIndicator>(LeadingEdgeProperty,
        TrailingEdgeProperty, RestHeightProperty, MaxTrailProperty, BarThicknessProperty, FillProperty);

    public NavigationRailIndicator()
    {
        _motion = new Transitions
        {
            new DoubleTransition
            {
                Property = LeadingEdgeProperty, Duration = LeadingDuration, Easing = new SplineEasing(0.33, 0, 0.1, 1)
            },
            new DoubleTransition
            {
                Property = TrailingEdgeProperty, Duration = TrailingDuration, Easing = new SplineEasing(0.33, 0, 0.67, 1)
            }
        };
        Transitions = _motion;
    }

    public double LeadingEdge
    {
        get => GetValue(LeadingEdgeProperty);
        set => SetValue(LeadingEdgeProperty, value);
    }

    public double TrailingEdge
    {
        get => GetValue(TrailingEdgeProperty);
        set => SetValue(TrailingEdgeProperty, value);
    }

    public double RestHeight
    {
        get => GetValue(RestHeightProperty);
        set => SetValue(RestHeightProperty, value);
    }

    public double MaxTrail
    {
        get => GetValue(MaxTrailProperty);
        set => SetValue(MaxTrailProperty, value);
    }

    public double BarThickness
    {
        get => GetValue(BarThicknessProperty);
        set => SetValue(BarThicknessProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>
    /// Centres the bar on <paramref name="center"/>. The first placement, and every layout-driven
    /// update, jumps straight to the target so only a selection change is seen as movement.
    /// Repeating the target of a running move is a no-op, so the same row can be requested twice in
    /// one turn without restarting the easing.
    /// </summary>
    public void MoveTo(double center, bool animated)
    {
        if (_hasPosition && Math.Abs(center - _target) <= 0.5)
            return;

        _target = center;

        if (!animated || !_hasPosition)
        {
            var motion = Transitions;
            Transitions = new Transitions();
            LeadingEdge = center;
            TrailingEdge = center;
            Transitions = motion;
            _hasPosition = true;
            return;
        }

        LeadingEdge = center;
        TrailingEdge = center;
    }

    public override void Render(DrawingContext context)
    {
        double thickness = BarThickness;
        double restHeight = RestHeight;
        if (thickness <= 0 || restHeight <= 0)
            return;

        double lead = LeadingEdge;
        double lag = TrailingEdge - lead;
        double limit = Math.Max(0, MaxTrail);
        if (Math.Abs(lag) > limit)
            lag = Math.Sign(lag) * limit;

        double half = restHeight / 2;
        double top = Math.Min(lead, lead + lag) - half;
        double radius = thickness / 2;
        context.DrawRectangle(Fill, null, new Rect(0, top, thickness, Math.Abs(lag) + restHeight), radius, radius);
    }
}
