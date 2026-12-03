using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace ArtifactVNManager.Views;

public sealed class LibraryItemsPanel : VirtualizingPanel
{
    public static readonly StyledProperty<bool> IsListViewProperty = AvaloniaProperty.Register<LibraryItemsPanel, bool>(nameof(IsListView));

    private const double CoverWidth = 150;
    private const double CoverSpacing = 30;
    private const double CoverRowHeight = 278;
    private const double CoverRowSpacing = 24;
    private const double ListRowHeight = 44;
    private readonly SortedDictionary<int, Control> _realized = new();
    private Rect _viewport;
    private int _columns = 1;
    private double _width = CoverWidth;

    static LibraryItemsPanel() => AffectsMeasure<LibraryItemsPanel>(IsListViewProperty);

    public LibraryItemsPanel() => EffectiveViewportChanged += UpdateViewport;

    public bool IsListView
    {
        get => GetValue(IsListViewProperty);
        set => SetValue(IsListViewProperty, value);
    }

    private double RowHeight => IsListView ? ListRowHeight : CoverRowHeight;
    private double RowStride => IsListView ? ListRowHeight : CoverRowHeight + CoverRowSpacing;
    private double ItemWidth => IsListView ? _width : Math.Min(_width, CoverWidth);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Items.Count == 0)
            return default;

        _width = double.IsFinite(availableSize.Width) ? availableSize.Width : Math.Max(_viewport.Width, CoverWidth);
        _columns = IsListView ? 1 : Math.Max(1, (int)((_width + CoverSpacing) / (CoverWidth + CoverSpacing)));
        int rows = (Items.Count - 1) / _columns + 1;
        int firstRow = Math.Clamp((int)Math.Floor(_viewport.Top / RowStride) - 1, 0, rows - 1);
        int lastRow = Math.Clamp((int)Math.Floor(_viewport.Bottom / RowStride) + 1, firstRow, rows - 1);
        int first = firstRow * _columns;
        int end = Math.Min(Items.Count, (lastRow + 1) * _columns);

        foreach (var (index, container) in _realized.ToArray())
        {
            // 保留持有键盘焦点的容器，避免滚动时回收它并中断键盘导航。
            if ((index < first || index >= end) && !container.IsKeyboardFocusWithin)
                Remove(index, container);
        }

        for (int index = first; index < end; index++)
            Realize(index);
        foreach (var container in _realized.Values)
            container.Measure(new Size(ItemWidth, RowHeight));

        return new Size(_width, (rows - 1) * RowStride + RowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, container) in _realized)
            container.Arrange(ItemBounds(index));
        return finalSize;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewStartingIndex >= 0 && e.NewItems is { } added:
                RemapRealized(index => index < e.NewStartingIndex ? index : index + added.Count);
                break;
            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex >= 0 && e.OldItems is { } removed:
                int end = e.OldStartingIndex + removed.Count;
                RemapRealized(index => index < e.OldStartingIndex ? index : index < end ? null : index - removed.Count);
                break;
            case NotifyCollectionChangedAction.Move when e.OldItems?.Count == 1
                && e.OldStartingIndex >= 0 && e.NewStartingIndex >= 0:
                RemapRealized(index => IndexAfterMove(index, e.OldStartingIndex, e.NewStartingIndex));
                break;
            default:
                foreach (var (index, container) in _realized.ToArray())
                    Remove(index, container);
                break;
        }
        InvalidateMeasure();
    }

    private void RemapRealized(Func<int, int?> map)
    {
        var changes = _realized.Select(item => (OldIndex: item.Key, NewIndex: map(item.Key), Container: item.Value)).ToArray();
        // 先重建完整的索引映射，再通知容器生成器，避免回调期间查到一半更新的索引。
        _realized.Clear();
        foreach (var (_, newIndex, container) in changes)
        {
            if (newIndex is { } index)
                _realized.Add(index, container);
        }

        foreach (var (oldIndex, newIndex, container) in changes)
        {
            if (newIndex is null)
                Detach(container);
            else if (newIndex.Value != oldIndex)
                ItemContainerGenerator!.ItemContainerIndexChanged(container, oldIndex, newIndex.Value);
        }
    }

    private static int IndexAfterMove(int index, int from, int to) => index switch
    {
        _ when index == from => to,
        _ when from < index && index <= to => index - 1,
        _ when to <= index && index < from => index + 1,
        _ => index
    };

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        _realized.Clear();
        _viewport = default;
        InvalidateMeasure();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsListViewProperty && ItemsControl is ListBox library)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (library.SelectedIndex >= 0)
                    library.ScrollIntoView(library.SelectedIndex);
            }, DispatcherPriority.Loaded);
        }
    }

    protected override Control? ContainerFromIndex(int index) => _realized.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, candidate) in _realized)
            if (ReferenceEquals(candidate, container))
                return index;
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible || !IsMeasureValid)
            return null;
        var container = Realize(index);
        var bounds = ItemBounds(index);
        container.Measure(bounds.Size);
        container.Arrange(bounds);
        container.BringIntoView();
        InvalidateMeasure();
        return container;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int index = from is Control control ? IndexFromContainer(control) : -1;
        int target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Next when index >= 0 => index + 1,
            NavigationDirection.Previous when index >= 0 => index - 1,
            NavigationDirection.Right when index >= 0 && !IsListView => index + 1,
            NavigationDirection.Left when index >= 0 && !IsListView => index - 1,
            NavigationDirection.Up when index >= 0 => index - _columns,
            NavigationDirection.Down when index >= 0 => index + _columns,
            _ => index
        };
        if (target == index)
            return from;
        if (wrap && Items.Count > 0)
            target = target < 0 ? Items.Count - 1 : target >= Items.Count ? 0 : target;
        return ScrollIntoView(target);
    }

    private Rect ItemBounds(int index) => new(index % _columns * (CoverWidth + CoverSpacing),
        index / _columns * RowStride, ItemWidth, RowHeight);

    private Control Realize(int index)
    {
        if (_realized.TryGetValue(index, out var container))
            return container;

        var generator = ItemContainerGenerator!;
        var item = Items[index];
        container = generator.NeedsContainer(item, index, out var recycleKey)
            ? generator.CreateContainer(item, index, recycleKey) : (Control)item!;
        _realized.Add(index, container);
        generator.PrepareItemContainer(container, item, index);
        AddInternalChild(container);
        generator.ItemContainerPrepared(container, item, index);
        return container;
    }

    private void Remove(int index, Control container)
    {
        Detach(container);
        _realized.Remove(index);
    }

    private void Detach(Control container)
    {
        ItemContainerGenerator!.ClearItemContainer(container);
        RemoveInternalChild(container);
    }

    private void UpdateViewport(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var viewport = e.EffectiveViewport.Intersect(new Rect(Bounds.Size));
        if (_viewport != viewport)
        {
            _viewport = viewport;
            InvalidateMeasure();
        }
    }
}
