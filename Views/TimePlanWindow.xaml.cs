using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class TimePlanWindow : ToolWindowBase
{
    readonly TimePlanner _planner;
    readonly DateTime? _due;
    internal Action? ConfigureHours { get; set; }
    bool _ready;
    internal int Minutes { get; private set; }
    internal DateTime? Start { get; private set; }

    internal TimePlanWindow(TodoViewModel task, TimePlanner planner, DateTime? suggested = null)
    {
        _planner = planner;
        _due = task.DueAt;
        InitializeComponent();
        Loaded += (_, _) => ChangeHours.Visibility = ConfigureHours == null ? Visibility.Collapsed : Visibility.Visible;
        RefreshHours();
        ApplyPlan.Visibility = task.IsDone ? Visibility.Collapsed : Visibility.Visible;
        Subject.Text = task.Text;
        Subject.ToolTip = task.Text;
        var deadline = _due is DateTime d ? Loc.F("P.Deadline", d.ToString("g")) : "";
        var full = (deadline.Length > 0 ? deadline + " · " : "") + Loc.Get("P.PlanTip");
        Deadline.ToolTip = full;
        Deadline.Text = full;
        SizeChanged += (_, e) =>
        {
            bool shortWindow = e.NewSize.Height < 445;
            Deadline.Text = shortWindow && deadline.Length > 0 ? deadline : full;
            Deadline.Margin = new Thickness(0, 3, 0, shortWindow ? 6 : 14);
        };
        foreach (int n in new[] { 15, 25, 45, 60 })
        {
            var button = new Button
            {
                Content = Loc.F("P.Minutes", n),
                Style = (Style)FindResource("ChipBtn"),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 5, 4)
            };
            button.Click += (_, _) => Duration.Text = n.ToString();
            Presets.Children.Add(button);
        }
        Duration.Text = (task.Item.EstimatedMinutes > 0 ? task.Item.EstimatedMinutes : 25).ToString();
        OnlyEstimate.IsChecked = !suggested.HasValue && !task.Item.PlanAt.HasValue && task.Item.EstimatedMinutes > 0;
        var now = DateTime.Now;
        var first = now.Date.AddMinutes(Math.Ceiling(now.TimeOfDay.TotalMinutes / 5) * 5);
        SetTime(suggested ?? task.Item.PlanAt ?? planner.Suggest(first, int.Parse(Duration.Text))?.Start ?? first);
        Day.DatePicked += RefreshPreview;
        _ready = true;
        RefreshPreview();
    }

    void RefreshHours() => HoursHint.Text = Loc.F("Hours.Hint", _planner.Hours.Description());

    void Hours_Click(object sender, RoutedEventArgs e)
    {
        ConfigureHours?.Invoke();
        RefreshHours();
        RefreshPreview();
    }

    void SetTime(DateTime value)
    {
        Day.SelectedDate = value.Date;
        Clock.Text = value.ToString("HH:mm");
    }

    bool ReadSlot(out TimeBlock slot)
    {
        slot = default;
        if (!int.TryParse(Duration.Text, out var minutes) || minutes is < 1 or > 480) return false;
        if (OnlyEstimate.IsChecked == true) { slot = new(default, minutes); return true; }
        if (Day.SelectedDate is not DateTime day || !TodoQuickParse.TryParseClockTime(Clock.Text.Trim(), out var time)) return false;
        slot = new(day.Date + time, minutes);
        return slot.Valid;
    }

    void Report(string message, bool warning = false)
    {
        Feedback.Text = message;
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Danger" : "Accent");
    }

    void RefreshPreview()
    {
        if (!_ready) return;
        Timing.Visibility = OnlyEstimate.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        ApplyPlan.IsEnabled = false;
        if (!ReadSlot(out var slot)) { Report(Loc.Get("P.PlanBad"), true); return; }
        if (OnlyEstimate.IsChecked == true) Report(Loc.F("P.Estimate", slot.Minutes));
        else if (_planner.Conflict(slot) is { } conflict)
        {
            Report(Loc.F("P.PlanConflict", conflict.Text) + " · " + conflict.PlanAt?.ToString("g"), true);
            return;
        }
        else
        {
            string range = Loc.F("P.PlanValid", slot.Start.ToString("g"), slot.End.ToString(slot.Start.Date == slot.End.Date ? "HH:mm" : "g"));
            bool late = slot.End > _due;
            if (late) range += Environment.NewLine + Loc.F("P.PlanLate", _due!.Value.ToString("g"));
            if (slot.Start < DateTime.Now) range += Environment.NewLine + Loc.Get("P.PlanTooLate");
            Report(range, late || slot.Start < DateTime.Now);
        }
        ApplyPlan.IsEnabled = true;
    }

    void Suggest_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadSlot(out var slot)) { Report(Loc.Get("P.PlanBad"), true); return; }
        var now = DateTime.Now;
        var start = now.Date.AddMinutes(Math.Ceiling(now.TimeOfDay.TotalMinutes / 5) * 5);
        if (_planner.Suggest(slot.Start > start ? slot.Start : start, slot.Minutes) is not { } choice)
        {
            Report(Loc.Get("P.PlanNoFree"), true);
            return;
        }
        SetTime(choice.Start);
        RefreshPreview();
    }

    void Edit_Changed(object sender, TextChangedEventArgs e) => RefreshPreview();
    void Estimate_Click(object sender, RoutedEventArgs e) => RefreshPreview();
    void Remove_Click(object sender, RoutedEventArgs e) { Start = null; Minutes = 0; DialogResult = true; }
    void Apply_Click(object sender, RoutedEventArgs e)
    {
        RefreshPreview();
        if (!ApplyPlan.IsEnabled || !ReadSlot(out var block)) return;
        Minutes = block.Minutes;
        Start = OnlyEstimate.IsChecked == true ? null : block.Start;
        DialogResult = true;
    }
}
