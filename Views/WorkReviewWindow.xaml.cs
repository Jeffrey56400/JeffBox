using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class WorkReviewWindow : ToolWindowBase
{
    readonly MainWindow _host;
    DateTime _week = FocusHistory.Monday(DateTime.Today);
    IReadOnlyList<FocusEntry> _shown = [];
    bool _confirm;

    internal WorkReviewWindow(MainWindow host, AppSettings settings)
    {
        _host = host;
        InitializeComponent();
        for (int i = 0; i < 7; i++)
        {
            var day = new CheckBox
            {
                Content = WorkHours.Name(i),
                Style = (Style)FindResource("ProjectCheck"),
                Margin = new Thickness(0, 0, 14, 5)
            };
            day.SetResourceReference(ForegroundProperty, "TextMain");
            Days.Children.Add(day);
        }
        LoadPreset(settings.PlanningHours);
        Track.IsChecked = settings.FocusLogEnabled;
        Refresh();
    }

    void Preset_Click(object sender, RoutedEventArgs e) =>
        LoadPreset(sender == Weekdays ? WorkHours.Weekdays : new());

    void LoadPreset(WorkHours hours)
    {
        for (int i = 0; i < 7; i++) ((CheckBox)Days.Children[i]).IsChecked = (hours.Days & 1 << i) != 0;
        Start.Text = WorkHours.Time(hours.Open);
        End.Text = WorkHours.Time(hours.Close);
        Split.IsChecked = hours.Split;
        Pause.Text = WorkHours.Time(hours.Pause);
        Resume.Text = WorkHours.Time(hours.Resume);
        Buffer.Text = hours.Buffer.ToString();
        Status.Text = "";
    }

    internal WorkHours? ReadHours()
    {
        static int Minute(string text) => TodoQuickParse.TryParseClockTime(text.Trim(), out var t) ? (int)t.TotalMinutes : -1;
        if (!int.TryParse(Buffer.Text, out int gap)) return null;
        int mask = 0;
        for (int i = 0; i < 7; i++) if (((CheckBox)Days.Children[i]).IsChecked == true) mask |= 1 << i;
        bool split = Split.IsChecked == true;
        var hours = new WorkHours
        {
            Days = mask,
            Open = Minute(Start.Text),
            Close = End.Text.Trim() == "24:00" ? 1440 : Minute(End.Text),
            Split = split,
            Pause = split ? Minute(Pause.Text) : 720,
            Resume = split ? Minute(Resume.Text) : 780,
            Buffer = gap
        };
        return hours.Valid ? hours : null;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ReadHours() is not { } hours) { Status.Text = Loc.Get("Hours.Bad"); return; }
        if (!_host.SaveHours(hours, Track.IsChecked == true)) { Status.Text = Loc.Get("Actions.Failed"); return; }
        DialogResult = true;
    }

    void Week_Click(object sender, RoutedEventArgs e)
    {
        _week = _week.AddDays(sender == Next ? 7 : -7);
        Refresh();
    }

    void Now_Click(object sender, RoutedEventArgs e) { _week = FocusHistory.Monday(DateTime.Today); Refresh(); }

    void Refresh()
    {
        SetConfirm(false);
        WeekRange.Text = _week.ToString("yyyy/MM/dd") + " – " + _week.AddDays(6).ToString("MM/dd");
        Next.IsEnabled = _week < FocusHistory.Monday(DateTime.Today);
        Previous.IsEnabled = _week.Year > 1;
        ReportError.Visibility = Visibility.Collapsed;
        Status.Text = "";
        Clear.IsEnabled = false;
        try
        {
            _shown = FocusHistory.Get(_week);
            Totals.ItemsSource = _host.ReviewTotals(_week, _shown);
            Clear.IsEnabled = _shown.Count > 0;
        }
        catch (Exception ex)
        {
            Totals.ItemsSource = null;
            AppLog.Warn("Focus.Review", "Could not load the weekly focus log.", ex);
            ReportError.Text = Loc.Get("Week.Error");
            ReportError.Visibility = Visibility.Visible;
        }
    }

    void SetConfirm(bool active)
    {
        _confirm = active;
        Clear.Content = Loc.Get(active ? "Week.Erase" : "Week.Clear");
        CancelClear.Visibility = Confirm.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    void CancelClear_Click(object sender, RoutedEventArgs e) => SetConfirm(false);
    void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!_confirm) { SetConfirm(true); return; }
        if (!_host.CanCapture) return;
        try
        {
            FocusHistory.Clear(_week, _shown);
            Refresh();
            Status.Text = Loc.Get("Week.Cleared");
        }
        catch (Exception ex)
        {
            Refresh();
            AppLog.Warn("Focus.Clear", "Could not clear the week.", ex);
            Status.Text = Loc.Get("Actions.Failed");
        }
    }
}
