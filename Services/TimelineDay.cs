using System.Globalization;

namespace TodoApp.Services;

public sealed record TimelineCaption(string Key, int Count, bool Expanded)
{
    public string Label => Loc.Get(Key);
    public string Glyph => Expanded ? "\uE70D" : "\uE76C";
}

public sealed record TimelineRow(TodoViewModel Task, bool PriorDay, bool Timing, bool CanStart, bool Paused)
{
    public DateTime? WorkStart { get; init; }
    public DateTime? DisplayDay { get; init; }
    public string TimeText => WorkStart?.Date < DisplayDay ? "00:00" : (WorkStart ?? Task.DueAt) is DateTime d ? d.ToString(PriorDay ? "MM/dd" : "HH:mm") : "—";
    public string Hint => WorkStart.HasValue ? Task.PlanText + " · " + Loc.Get("P.PlanFirst")
        : Task.DueAt is DateTime due ? due.ToString("yyyy-MM-dd HH:mm") : Loc.Get("Timeline.Unscheduled");
    public string Status => Task.IsDone ? Loc.Get("FilterDone")
        : Timing ? Loc.Get(Paused ? "Focus.Paused" : "Timeline.Running")
        : Task.Priority == 3 ? Loc.Get("Timeline.Priority")
        : Task.IsOverdue ? Loc.Get("Timeline.Overdue")
        : Task.SubProgress;
    public string Description
    {
        get
        {
            if (WorkStart is DateTime start)
            {
                var schedule = TaskSchedule.From(Task.Item);
                var day = DisplayDay ?? start.Date;
                var block = schedule.CarryDay != null
                    ? Loc.F("Time.Piece", schedule.Range(day), schedule.MinutesOn(day), schedule.Minutes)
                    : Loc.F("P.Slot", schedule.Range(day), schedule.Minutes);
                return block
                    + (Task.DueAt is DateTime due ? " · " + Loc.F("P.Deadline",due.ToString("g")) : "");
            }
            if (Task.Item.EstimatedMinutes > 0)
                return Task.DueAt is { } deadline ? Loc.F("P.Deadline",deadline.ToString("HH:mm")) + " · " + Task.PlanText : Task.PlanText;
            if (Task.Parent != null) return Task.Breadcrumb;
            if (Task.HasRecurrence) return Task.RecurrenceText;
            var details = Task.Details.AsSpan().TrimStart();
            if (details.Length > 140) details = details[..(char.IsHighSurrogate(details[139]) ? 139 : 140)];
            int end = details.IndexOfAny('\r', '\n');
            return (end < 0 ? details : details[..end]).ToString();
        }
    }
}

internal sealed record TimelineDate(DateTime Date, int Count, int Done, bool Selected, bool Today)
{
    public int Number => Date.Day;
    public string DayName => Loc.Lang == "en" ? Date.ToString("ddd", CultureInfo.InvariantCulture)
        : "周" + "日一二三四五六"[(int)Date.DayOfWeek];
    public string Hint => Date.ToString("yyyy-MM-dd") + "  ·  " + Loc.F("Timeline.Progress", Done, Count);
    public bool HasTasks => Count > 0;
    public bool Complete => Count > 0 && Count == Done;
}

internal sealed record TimelineDay(List<TimelineDate> Week, List<TodoViewModel> Scheduled,
    List<TodoViewModel> Overdue, List<TodoViewModel> Unscheduled)
{
    internal static TimelineDay Build(IEnumerable<TodoViewModel> roots, DateTime selected, DateTime today)
    {
        var date = selected.Date;
        var monday = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        int days = Math.Min(7, (DateTime.MaxValue.Date - monday).Days + 1);
        int[] counts = new int[days], done = new int[days];
        List<TodoViewModel> scheduled = [], late = [], unscheduled = [];
        foreach (var parent in roots)
        foreach (var task in parent.Flatten())
        {
            var timing = TaskSchedule.From(task.Item);
            if (timing.Includes(date)) scheduled.Add(task);
            else if (date == today.Date && timing.Due < date && !task.IsDone) late.Add(task);
            else if (timing.Due == null && timing.Plan == null && (!task.IsDone || task.CompletedAt?.Date == date))
                unscheduled.Add(task);

            void Count(DateTime day)
            {
                int slot = (day.Date - monday).Days;
                if (slot < 0 || slot >= days) return;
                counts[slot]++;
                if (task.IsDone) done[slot]++;
            }
            if (timing.Plan is DateTime start) Count(start);
            if (timing.CarryDay is DateTime next) Count(next);
            if (timing.Due is DateTime due && !timing.On(due)) Count(due);
        }
        List<TimelineDate> week = [];
        for (int i = 0; i < days; i++)
        {
            var d = monday.AddDays(i);
            week.Add(new(d, counts[i], done[i], d == date, d == today.Date));
        }
        return new(week,
            scheduled.OrderBy(t => TaskSchedule.From(t.Item).SortKey(date)).ThenByDescending(t => t.Priority).ToList(),
            late.OrderBy(t => t.DueAt).ThenByDescending(t => t.Priority).ToList(),
            unscheduled.OrderBy(t => t.IsDone).ThenByDescending(t => t.Priority).ToList());
    }

    internal static TodoQuickParseResult Parse(string input, DateTime now, DateTime selected)
    {
        var parsed = TodoQuickParse.Parse(input, now);
        if (parsed.DueAt != null) return parsed;
        var title = parsed.Title;
        int space = title.IndexOf(' ');
        if (space <= 0 || !TodoQuickParse.TryParseClockTime(title[..space], out var time)) return parsed;
        var rest = title[(space + 1)..].Trim();
        return rest.Length == 0 ? parsed : parsed with
        {
            Title = rest, DueAt = DateTime.SpecifyKind(selected.Date + time, DateTimeKind.Unspecified),
            HasExplicitTime = true, ReminderEnabled = false
        };
    }
}
