using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

// The diagram uses saved geometry only. No window contents are captured.
internal sealed class LayoutMap : Canvas
{
    IReadOnlyList<MonitorDisplayInfo> _screens = [];
    IReadOnlyList<LayoutSlot> _slots = [];
    int _selected;
    internal event Action<int>? Pick;
    internal LayoutMap()
    {
        Height = 142;
        Margin = new Thickness(0, 2, 8, 8);
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "Surface2");
        SizeChanged += (_, _) => Draw();
    }

    internal void Update(IReadOnlyList<MonitorDisplayInfo> screens, IReadOnlyList<LayoutSlot> slots, int selected)
    {
        _screens = screens; _slots = slots; _selected = selected;
        Draw();
    }

    void Draw()
    {
        Children.Clear();
        if (_screens.Count == 0 || ActualWidth < 30 || ActualHeight < 30) return;
        var areas = _screens.Select(m => m.WorkArea).ToArray();
        int left = areas.Min(a => a.Left), top = areas.Min(a => a.Top);
        double w = areas.Max(a => a.Left + (double)a.Width) - left, h = areas.Max(a => a.Top + (double)a.Height) - top;
        if (w <= 0 || h <= 0) return;
        double scale = Math.Min((ActualWidth - 16) / w, (ActualHeight - 16) / h);
        void Place(PixelRect rect, string? caption, string description, bool active, bool matched, int index = -1)
        {
            var frame = new Border
            {
                Width = Math.Max(1, rect.Width * scale - 1),
                Height = Math.Max(1, rect.Height * scale - 1),
                BorderThickness = new Thickness(active ? 2 : 1),
                CornerRadius = new CornerRadius(3),
                ToolTip = description,
                ClipToBounds = true
            };
            frame.SetResourceReference(Border.BorderBrushProperty, active ? "Accent" : caption == null ? "Line" : matched ? "TextSub" : "Danger");
            if (caption != null)
            {
                var tint = new Border { Opacity = active ? .28 : .09 };
                tint.SetResourceReference(Border.BackgroundProperty, matched ? "Accent" : "Danger");
                var text = Label(caption, 12, true);
                text.VerticalAlignment = VerticalAlignment.Center;
                text.HorizontalAlignment = HorizontalAlignment.Center;
                frame.Child = new Grid { Children = { tint, text } };
                frame.Cursor=System.Windows.Input.Cursors.Hand;
                frame.Background=Brushes.Transparent;
                frame.MouseLeftButtonDown+=(_,e)=>{e.Handled=true;Pick?.Invoke(index);};
            }
            SetLeft(frame, (ActualWidth - w * scale) / 2 + (rect.Left - (double)left) * scale);
            SetTop(frame, (ActualHeight - h * scale) / 2 + (rect.Top - (double)top) * scale);
            Children.Add(frame);
        }
        foreach (var screen in _screens) Place(screen.WorkArea, null, screen.DeviceName, false, true);
        foreach (var slot in _slots.OrderBy(s => s.Number == _selected + 1))
            Place(slot.Target, slot.Number.ToString("00"), slot.ToString(), slot.Number == _selected + 1, slot.Selected != null, slot.Number-1);
    }
}
