using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class ActivityWindow : ToolWindowBase
{
    readonly IEnumerable<TodoViewModel> _roots;
    readonly Dictionary<DateTime, List<TodoViewModel>> _days = new();
    readonly Dictionary<int,Dictionary<DateTime,int>> _years=new();
    bool _refreshPending;
    internal event Action<Guid>? OpenTask;
    internal event Action? Review;
    void Review_Click(object sender, RoutedEventArgs e) => Review?.Invoke();

    internal ActivityWindow(IEnumerable<TodoViewModel> roots)
    {
        _roots = roots;
        InitializeComponent();
        Map.Picked += SelectDate;
        BarPairs.Picked += SelectDate;
        Loaded += (_, _) =>
        {
            Theme.Changed += ThemeChanged;
            Map.Focus();
            SelectDate(DateTime.Today);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ScrollToSelection);
        };
        Closed += (_, _) => Theme.Changed -= ThemeChanged;
        Index();
    }

    void ThemeChanged(string _)
    {
        Map.InvalidateVisual();
        BarPairs.InvalidateVisual();
    }

    internal void ScheduleRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshPending = false;
            if (!IsLoaded) return;
            Index();
            SelectDate(Map.Day);
        });
    }

    void Index()
    {
        _days.Clear();
        _years.Clear();
        foreach (var root in _roots)
        foreach (var task in root.Flatten())
        {
            if (!task.IsDone || task.CompletedAt is not { } stamp || stamp.Date > DateTime.Today) continue;
            if (!_days.TryGetValue(stamp.Date, out var rows)) _days.Add(stamp.Date, rows = []);
            rows.Add(task);
            if(!_years.TryGetValue(stamp.Year,out var year))_years[stamp.Year]=year=[];
            year[stamp.Date]=rows.Count;
        }
    }

    void SelectDate(DateTime day)
    {
        if (day.Date > DateTime.Today) day = DateTime.Today;
        var selected = day.Date;
        var counts = _years.GetValueOrDefault(selected.Year) ?? [];
        YearText.Text = selected.Year.ToString(CultureInfo.InvariantCulture);
        YearSummary.Text = Loc.F("Activity.Summary", counts.Values.Sum(), counts.Count);
        Previous.IsEnabled = selected.Year > 1;
        Next.IsEnabled = selected.Year < DateTime.Today.Year;
        Map.Set(selected, counts);
        DaySummary.Text = Map.Describe(selected);
        WeekSummary.Text=BarPairs.Set(selected,date=>_days.GetValueOrDefault(date)?.Count??0);
        var rows = _days.GetValueOrDefault(selected);
        DayTasks.ItemsSource = rows?.OrderBy(t => t.CompletedAt).ToArray();
        EmptyDay.Visibility = rows == null ? Visibility.Visible : Visibility.Collapsed;
        ScrollToSelection();
    }

    void ScrollToSelection()
    {
        var cell = Map.Cell(Map.Day);
        if (cell.Left < Viewport.HorizontalOffset || cell.Right > Viewport.HorizontalOffset + Viewport.ViewportWidth)
            Viewport.ScrollToHorizontalOffset(Math.Max(0, cell.X - Viewport.ViewportWidth * .5));
    }

    void MoveYear(object sender, RoutedEventArgs e) => SelectDate(Map.Day.AddYears(((Button)sender).Tag as string == "1" ? 1 : -1));
    void GoToday(object sender, RoutedEventArgs e) => SelectDate(DateTime.Today);
    void TaskDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(DayTasks, source) is ListBoxItem { Content: TodoViewModel task })
            OpenTask?.Invoke(task.Id);
    }

    void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key == Key.Enter && DayTasks.IsKeyboardFocusWithin && DayTasks.SelectedItem is TodoViewModel task)
        {
            e.Handled = true;
            OpenTask?.Invoke(task.Id);
        }
    }
}

public sealed class ActivityMap : FrameworkElement
{
    const double Gutter = 35, Header = 24, Pitch = 15;
    IReadOnlyDictionary<DateTime,int> _counts = new Dictionary<DateTime,int>();
    internal DateTime Day { get; private set; } = DateTime.Today;
    internal event Action<DateTime>? Picked;
    DateTime Start => new(Day.Year, 1, 1);
    int Offset => ((int)Start.DayOfWeek + 6) % 7;
    int Length => DateTime.IsLeapYear(Day.Year) ? 366 : 365;
    double Column => Math.Max(11, (ActualWidth - Gutter - 3) / ((Offset + Length + 6) / 7));

    internal void Set(DateTime day, IReadOnlyDictionary<DateTime,int> counts)
    {
        Day = day;
        _counts = counts;
        AutomationProperties.SetName(this, Describe(day));
        InvalidateVisual();
    }

    internal string Describe(DateTime day) => Loc.F("Activity.Day", day.ToString("yyyy-MM-dd"), _counts.GetValueOrDefault(day));

    internal Rect Cell(DateTime day)
    {
        int slot = Offset + day.DayOfYear - 1;
        return new Rect(Gutter + slot / 7 * Column, Header + slot % 7 * Pitch, Column - 2.5, Pitch - 2.5);
    }

    DateTime? Hit(Point point)
    {
        int col = (int)Math.Floor((point.X - Gutter) / Column), row = (int)Math.Floor((point.Y - Header) / Pitch);
        int i = col * 7 + row - Offset;
        if (col < 0 || row is < 0 or > 6 || i < 0 || i >= Length) return null;
        var date = Start.AddDays(i);
        return date <= DateTime.Today ? date : null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var day = Hit(e.GetPosition(this));
        ToolTip = day.HasValue ? Describe(day.Value) : null;
        Cursor = day.HasValue ? Cursors.Hand : Cursors.Arrow;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Hit(e.GetPosition(this)) is { } day) { Focus(); Picked?.Invoke(day); e.Handled = true; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var days = e.Key switch { Key.Up => -1, Key.Down => 1, Key.Left => -7, Key.Right => 7, _ => 0 };
        if (days == 0) { base.OnKeyDown(e); return; }
        e.Handled = true;
        if (days < 0 && Day.Ticks < TimeSpan.FromDays(-days).Ticks) return;
        var date = Day.AddDays(days);
        if (date <= DateTime.Today) Picked?.Invoke(date);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var accent = Theme.Brush("Accent");
        var empty = Theme.Brush("Pill");
        var fg = Theme.Brush("TextSub");
        var culture = CultureInfo.GetCultureInfo(Loc.Lang == "zh" ? "zh-CN" : "en-US");
        var font = new Typeface("Segoe UI, Microsoft YaHei UI");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y) => dc.DrawText(new FormattedText(text, culture,
            FlowDirection.LeftToRight, font, 11, fg, dpi), new Point(x, y));
        for (int i = 0; i < 7; i += 2)
            Label(culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((i + 1) % 7)), 0, Header + i * Pitch - 1);
        for (int month = 1; month <= 12; month++)
            Label(new DateTime(Day.Year, month, 1).ToString("MMM", culture), Cell(new DateTime(Day.Year, month, 1)).X, 1);

        var today = DateTime.Today;
        var start = Start;
        for (int i = 0; i < Length; i++)
        {
            var date = start.AddDays(i);
            int n = _counts.GetValueOrDefault(date);
            var opacity = n switch { 0 => date > today ? .32 : 1d, 1 => .31, <= 3 => .57, <= 6 => .79, _ => 1d };
            var rect = Cell(date);
            dc.PushOpacity(opacity);
            dc.DrawRoundedRectangle(n == 0 ? empty : accent, null, rect, 2, 2);
            dc.Pop();
            if (date == Day)
            {
                rect.Inflate(.7, .7);
                dc.DrawRoundedRectangle(null, new Pen(Theme.Brush("TextMain"), 1.6), rect, 3, 3);
            }
        }
    }
}
