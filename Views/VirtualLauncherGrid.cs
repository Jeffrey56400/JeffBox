using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TodoApp.Views;

// The launcher has an outer ScrollViewer shared by its list and grid layouts.
// Only large result sets need container virtualization. Small sets retain full slots.
public sealed class VirtualLauncherGrid : VirtualizingPanel
{
    internal const int Threshold = 320;
    ScrollViewer? _outer;
    int _columns = 1;
    double _pitch;
    int _bring = -1;

    internal static readonly DependencyProperty ColumnCountProperty = DependencyProperty.RegisterAttached(
        "ColumnCount", typeof(int), typeof(VirtualLauncherGrid), new PropertyMetadata(1));

    public VirtualLauncherGrid()
    {
        Loaded += (_, _) => Connect();
        Unloaded += (_, _) =>
        {
            if (_outer != null) _outer.ScrollChanged -= Scrolled;
            _outer = null;
        };
    }

    void Connect()
    {
        if (_outer != null) return;
        DependencyObject? parent = ItemsControl.GetItemsOwner(this);
        while (parent != null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not ScrollViewer viewer) return;
        _outer = viewer;
        viewer.ScrollChanged += Scrolled;
        InvalidateMeasure();
    }

    void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource == _outer && (e.VerticalChange != 0 || e.ViewportHeightChange != 0))
            InvalidateMeasure();
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs e)
    {
        base.OnItemsChanged(sender, e);
        _bring = -1;
        if (e.Action is NotifyCollectionChangedAction.Move or NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace)
        {
            var position = e.Action == NotifyCollectionChangedAction.Move ? e.OldPosition : e.Position;
            if (e.ItemUICount > 0 && position.Index >= 0) RemoveInternalChildRange(position.Index, e.ItemUICount);
        }
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        if (owner == null || index < 0 || index >= owner.Items.Count) return;
        if (_outer != null && _pitch > 0)
        {
            double top = index / _columns * _pitch;
            if (top < _outer.VerticalOffset) _outer.ScrollToVerticalOffset(top);
            else if (top + _pitch > _outer.VerticalOffset + _outer.ViewportHeight)
                _outer.ScrollToVerticalOffset(Math.Max(0, top + _pitch - _outer.ViewportHeight));
        }
        _bring = index;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        if (owner == null) return new();
        Connect();
        int count = owner.Items.Count;
        bool list = LaunchToolView.GetViewMode(this) == LaunchToolView.ViewModeList;
        int cell = (int)GetValue(LauncherGrid.CellWidthProperty);
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Math.Max(owner.ActualWidth, cell);
        _columns = list ? 1 : LauncherGrid.ColumnsFor(width, cell);
        if (!list && LaunchToolView.GetFocusGrid(this) && count > 0)
        {
            int maximum = LauncherGrid.ColumnsFor(width, Math.Max(84, cell - 14));
            int rows = (count + maximum - 1) / maximum;
            _columns = (count + rows - 1) / rows;
        }
        owner.SetValue(ColumnCountProperty, _columns);
        var margin = (Thickness)FindResource(list ? "LauncherRowGap" : "LauncherTileGap");
        _pitch = (double)FindResource(list ? "LauncherRowHeight" : "LauncherCellHeight") + margin.Top + margin.Bottom;
        double height = Math.Max(_pitch, (_outer?.ViewportHeight ?? 0) > 0 ? _outer!.ViewportHeight : 560);
        double extent = (count + _columns - 1) / _columns * _pitch;
        double offset = Math.Clamp(_outer?.VerticalOffset ?? 0, 0, Math.Max(0, extent - height));
        if (_bring >= 0)
        {
            var y = _bring / _columns * _pitch;
            if (y < offset || y + _pitch > offset + height) offset = Math.Max(0, y + _pitch - height);
            _bring = -1;
        }
        int first = Math.Max(0, (int)(offset / _pitch) - 2) * _columns;
        int last = Math.Min(count, ((int)Math.Ceiling((offset + height) / _pitch) + 2) * _columns);
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        for (int k = children.Count - 1; k >= 0; k--)
        {
            int index = generator.IndexFromGeneratorPosition(new GeneratorPosition(k, 0));
            if (index >= first && index < last || children[k].IsKeyboardFocusWithin || children[k].IsMouseCaptureWithin) continue;
            generator.Remove(new GeneratorPosition(k, 0), 1);
            RemoveInternalChildRange(k, 1);
        }
        if (first < last)
        {
            var position = generator.GeneratorPositionFromIndex(first);
            int child = position.Offset == 0 ? position.Index : position.Index + 1;
            using (generator.StartAt(position, GeneratorDirection.Forward, true))
            {
                for (int i = first; i < last; i++, child++)
                {
                    if (generator.GenerateNext(out bool created) is not UIElement item) break;
                    if (created)
                    {
                        if (child == children.Count) AddInternalChild(item); else InsertInternalChild(child, item);
                        generator.PrepareItemContainer(item);
                        LauncherGrid.SetReady(item, true);
                    }
                    item.Measure(new Size(width / _columns, _pitch));
                }
            }
        }
        return new Size(width, extent);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = finalSize.Width / _columns;
        var children = InternalChildren;
        for (int i = 0; i < children.Count; i++)
        {
            int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index >= 0) children[i].Arrange(new Rect(index % _columns * width, index / _columns * _pitch, width, _pitch));
        }
        return finalSize;
    }
}
