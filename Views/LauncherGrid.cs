using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TodoApp.Views;

/// <summary>
/// Keep every item slot available for keyboard navigation, automation and drag hit testing.
/// Build the heavier icon and label visuals once, when their row approaches the viewport.
/// </summary>
public sealed class LauncherGrid : UniformGrid
{
    public static readonly DependencyProperty ReadyProperty =
        DependencyProperty.RegisterAttached("Ready", typeof(bool), typeof(LauncherGrid), new PropertyMetadata(false));

    public static bool GetReady(DependencyObject target) => (bool)target.GetValue(ReadyProperty);
    public static void SetReady(DependencyObject target, bool value) => target.SetValue(ReadyProperty, value);

    ScrollViewer? _scroller;
    double _pitch;

    public LauncherGrid()
    {
        Loaded += (_, _) =>
        {
            // Use the outer scrolling surface, not the ListBox's internal presenter.
            if (_scroller != null) return;
            DependencyObject? node = ItemsControl.GetItemsOwner(this);
            while (node != null && node is not ScrollViewer)
                node = VisualTreeHelper.GetParent(node);
            if (node is ScrollViewer scroller)
            {
                _scroller = scroller;
                scroller.ScrollChanged += OnScroll;
                RevealRows();
            }
        };
        Unloaded += (_, _) =>
        {
            if (_scroller != null) _scroller.ScrollChanged -= OnScroll;
            _scroller = null;
        };
    }

    internal static int ColumnsFor(double width) =>
        ColumnsFor(width,106);

    internal static int ColumnsFor(double width, int cell) =>
        double.IsFinite(width) ? Math.Max(1, (int)(width / Math.Max(1,cell))) : 1;

    internal static readonly DependencyProperty CellWidthProperty = DependencyProperty.RegisterAttached(
        "CellWidth",typeof(int),typeof(LauncherGrid),new FrameworkPropertyMetadata(106,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

    protected override Size MeasureOverride(Size availableSize)
    {
        int cell = (int)GetValue(CellWidthProperty);
        int columns = LaunchToolView.GetViewMode(this) == LaunchToolView.ViewModeList ? 1 : ColumnsFor(availableSize.Width,cell);
        if (LaunchToolView.GetFocusGrid(this) && InternalChildren.Count > 0)
        {
            int max = ColumnsFor(availableSize.Width,Math.Max(84,cell-14));
            int rows = (InternalChildren.Count + max - 1) / max;
            columns = (InternalChildren.Count + rows - 1) / rows;
        }
        if (Columns != columns) Columns = columns;
        if (InternalChildren.Count != 0)
        {
            var first = InternalChildren[0];
            if (!GetReady(first)) SetReady(first, true);
            first.Measure(new Size(availableSize.Width / columns, double.PositiveInfinity));
            _pitch = first.DesiredSize.Height;
            RevealRows();
        }
        return base.MeasureOverride(availableSize);
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource == _scroller && (e.VerticalChange != 0 || e.ViewportHeightChange != 0))
            RevealRows();
    }

    void RevealRows()
    {
        if (Columns <= 0 || _pitch <= 0) return;
        int first = 0, end = InternalChildren.Count;
        if (end > 36)
        {
            double offset = _scroller?.VerticalOffset ?? 0;
            double height = _scroller is { ViewportHeight: > 0 } ? _scroller.ViewportHeight : 480;
            first = Math.Max(0, (int)(offset / _pitch) - 2) * Columns;
            end = Math.Min(end, ((int)Math.Ceiling((offset + height) / _pitch) + 2) * Columns);
        }
        for (int i = first; i < end; i++)
        {
            var child = InternalChildren[i];
            if (!GetReady(child)) SetReady(child, true);
        }
    }
}
