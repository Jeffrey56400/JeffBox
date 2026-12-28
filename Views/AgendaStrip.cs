using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;

public sealed class AgendaStrip : FrameworkElement
{
    readonly DispatcherTimer _minute = new() { Interval = TimeSpan.FromMinutes(1) };
    DayLoad? _day;
    WorkHours _hours = new();
    internal event Action? Inspect;
    public AgendaStrip()
    {
        Cursor = Cursors.Hand; Focusable = true;
        _minute.Tick += (_, _) => { Describe(); InvalidateVisual(); };
        ToolTipOpening += (_,_)=>Describe();
        IsVisibleChanged += (_, _) => Clock();
        Loaded += (_, _) => Clock();
        Unloaded += (_, _) => _minute.Stop();
        MouseLeftButtonUp += (_, e) => { Inspect?.Invoke(); e.Handled = true; };
        KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Inspect?.Invoke(); e.Handled = true; } };
    }
    void Clock()
    {
        _minute.Stop();
        if (IsLoaded && IsVisible && _day != null && !AppSettings.Current.LowPowerMode) _minute.Start();
    }
    internal void SetPlan(DayLoad? day, WorkHours hours)
    {
        _day = day; _hours = hours;
        Describe();
        Clock(); InvalidateVisual();
    }
    void Describe()
    {
        var now=DateTime.Now;
        string summary="";
        if (_day is { } day && day.Day==now.Date)
        {
            var opening=day.NextOpening(now);
            summary = ToolUi.L($"今日计划 {day.Planned} 分钟 · 点击查看每周容量",
                $"{day.Planned} min planned · View weekly capacity") + Environment.NewLine;
            if(opening is {} gap)
            {
                string end=gap.End.Date==day.Day?gap.End.ToString("HH:mm"):"24:00";
                summary+=ToolUi.L($"最近空档   {gap.Start:HH:mm}–{end}   ·   {gap.Minutes} 分钟",
                    $"Next opening   {gap.Start:HH:mm}–{end}   ·   {gap.Minutes} min");
            }
            else summary+=ToolUi.L("今日工作时段内已无可用空档","No openings left in today's work hours");
        }
        ToolTip=summary.Length==0?null:summary;
        System.Windows.Automation.AutomationProperties.SetName(this,summary);
    }
    protected override void OnRender(DrawingContext dc)
    {
        var now=DateTime.Now;
        if (_day == null || ActualWidth < 2 || !_hours.Valid || _day.Day!=now.Date) return;
        double y = ActualHeight * .5;
        double X(DateTime value) => Math.Clamp(((value - _day.Day).TotalMinutes - _hours.Open) / (_hours.Close - _hours.Open), 0, 1) * ActualWidth;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        void Draw(DateTime a, DateTime b, Brush brush, double height)
        {
            double left = X(a), right = X(b);
            if (right > left) dc.DrawRoundedRectangle(brush, null, new Rect(left, y - height / 2, right - left, height), 2, 2);
        }
        foreach (var range in _hours.Slots(_day.Day)) Draw(range.Start, range.End, Theme.Brush("Line"), 4);
        if (_day.NextOpening(now) is {} gap) Draw(gap.Start,gap.End,Theme.Brush("Success"),3);
        foreach (var span in _day.Busy) Draw(span.Start, span.End, Theme.Brush("Accent"), 5);
        if (now.Date == _day.Day && X(now) > 0 && X(now) < ActualWidth)
            dc.DrawEllipse(Theme.Brush("TextMain"), null, new Point(X(now), y), 3, 3);
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(Theme.Brush("Accent"), 1), new Rect(RenderSize));
    }
}
