using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

// Pairs compare the week ending at the selected date to the preceding seven days.
public sealed class ActivityBars : FrameworkElement
{
    readonly int[] _counts = new int[14];
    int _max = 1;
    DateTime _end;
    internal event Action<DateTime>? Picked;
    DateTime? DateAt(int index) => index is >= 0 and < 14 && _end.Ticks >= (13 - index) * TimeSpan.TicksPerDay
        ? _end.AddDays(index - 13) : null;

    internal string Set(DateTime end, Func<DateTime, int> count)
    {
        _end = end.Date;
        int last = 0, previous = 0, active = 0;
        _max = 1;
        for (int i = 0; i < 14; i++)
        {
            var value = DateAt(i) is { } day ? count(day) : 0;
            _counts[i] = value;
            _max = Math.Max(_max, value);
            if (i < 7) previous += value;
            else { last += value; if (value > 0) active++; }
        }
        var summary = L($"近 7 天 {last} 项   ·   前 7 天 {previous} 项   ·   活跃 {active} 天",
                      $"7 days {last}   ·   Prior 7 days {previous}   ·   Active {active} days");
        AutomationProperties.SetName(this, summary);
        ToolTip = summary;
        InvalidateVisual();
        return summary;
    }

    internal int IndexAt(double x, double width)
    {
        if (width <= 0 || x < 0 || x >= width) return -1;
        double section = 7 * x / width;
        int pair = (int)section;
        return pair + (section - pair < .5 ? 0 : 7);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = IndexAt(e.GetPosition(this).X, ActualWidth);
        if (DateAt(i) is not { } date) return;
        Cursor = Cursors.Hand;
        ToolTip = date.ToString("yyyy-MM-dd") + "  ·  " + _counts[i] +
            (i < 7 ? L(" 项 · 前 7 天", " tasks · prior week") : L(" 项 · 近 7 天", " tasks · recent week"));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (DateAt(IndexAt(e.GetPosition(this).X, ActualWidth)) is { } date)
        {
            Picked?.Invoke(date);
            e.Handled = true;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 28 || ActualHeight < 4) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double pitch = ActualWidth / 7;
        for (int i = 0; i < 14; i++)
        {
            if (DateAt(i) == null) continue;
            double x = pitch * (i % 7 + (i < 7 ? .08 : .50));
            double h = Math.Max(2, (ActualHeight - 3) * _counts[i] / _max);
            var brush = TodoApp.Services.Theme.Brush(_counts[i] == 0 ? "Line" : i < 7 ? "ScrollThumb" : "Accent");
            dc.DrawRoundedRectangle(brush, null, new Rect(x, ActualHeight - h - 1, pitch * .34, h), 1.5, 1.5);
        }
    }
}
