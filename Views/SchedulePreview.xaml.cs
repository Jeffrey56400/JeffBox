using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class SchedulePreview : UserControl
{
    DateTime? _due;
    bool _remind;
    bool _manual;
    internal EntryChoice Choice { get; set; }
    internal event Action? Changed;
    internal event Action<bool>? ManualReminderChanged;

    public SchedulePreview() => InitializeComponent();

    internal void Refresh(string raw, DateTime day, DateTime? manualDue = null, bool manualRemind = false)
    {
        var now = DateTime.Now;
        _manual = manualDue.HasValue;
        var parsed = string.IsNullOrWhiteSpace(raw) ? null : TimelineDay.Parse(raw, now, day);
        bool timed = parsed?.DueAt != null;
        if (!timed) Choice = EntryChoice.Auto;
        if (parsed == null || (!timed && !_manual))
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        bool literal = !_manual && Choice == EntryChoice.Literal;
        _due = _manual ? manualDue : literal ? null : parsed.DueAt;
        _remind = _manual ? manualRemind : EntryPlan.WantsReminder(Choice, parsed.ReminderEnabled);
        Visibility = Visibility.Visible;
        LiteralButton.Visibility = timed && !_manual ? Visibility.Visible : Visibility.Collapsed;
        LiteralButton.Content = Loc.Get(literal ? "Entry.Recognize" : "Entry.Literal");
        ReminderButton.Visibility = _due.HasValue ? Visibility.Visible : Visibility.Collapsed;
        string label;
        if (_due is DateTime due)
        {
            string when = due.Date == now.Date ? Loc.Get("CalToday") :
                due.Date == now.Date.AddDays(1) ? Loc.Get("Entry.Tomorrow") :
                due.ToString(due.Year == now.Year ? "MM/dd" : "yyyy/MM/dd");
            label = $"{when} {due:HH:mm}";
            if (_manual) label += " · " + Loc.Get("Entry.Manual");
            if (due < now) label += " · " + Loc.Get("Entry.Past");
        }
        else label = Loc.Get("Entry.AsText");
        PlanLabel.Text = label;
        PlanLabel.ToolTip = label;
        PlanLabel.SetResourceReference(TextBlock.ForegroundProperty, _due < now ? "Danger" : "TextBody");
        PlanIcon.Text = literal ? "\uE70B" : "\uE787";
        ReminderIcon.Text = _remind ? "\uEA8F" : "\uE7ED";
        ReminderText.Text = Loc.Get(_remind ? "Entry.On" : "Entry.Off");
        AutomationProperties.SetName(ReminderButton, ReminderText.Text);
        ReminderButton.SetResourceReference(ForegroundProperty, _remind ? "Accent" : "TextSub");
    }

    void Literal_Click(object sender, RoutedEventArgs e)
    {
        Choice = Choice == EntryChoice.Literal ? EntryChoice.Auto : EntryChoice.Literal;
        Changed?.Invoke();
    }

    void Reminder_Click(object sender, RoutedEventArgs e)
    {
        if (!_due.HasValue) return;
        if (_manual) ManualReminderChanged?.Invoke(!_remind);
        else Choice = _remind ? EntryChoice.Silent : EntryChoice.Remind;
        Changed?.Invoke();
    }
}
