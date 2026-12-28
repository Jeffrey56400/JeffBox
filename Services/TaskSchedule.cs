using TodoApp.Models;

namespace TodoApp.Services;

internal enum MovePart { Plan, Deadline, Both }

// Wall clock values, half-open intervals. A plan is limited to 480 minutes.
internal readonly record struct TaskSchedule(DateTime? Plan, int Minutes, DateTime? Due)
{
    internal static TaskSchedule From(TodoItem item) => new(item.PlanAt, item.EstimatedMinutes, item.DueAt);
    internal DateTime? End => Plan?.AddMinutes(Minutes);
    internal DateTime? CarryDay => Plan is DateTime start && End is DateTime end && end.Date > start.Date && end != end.Date
        ? end.Date : null;
    internal bool On(DateTime day) => Plan?.Date == day.Date || CarryDay == day.Date;
    internal bool Includes(DateTime day, bool dueOnly = false) => Due?.Date == day.Date || !dueOnly && On(day);
    internal bool Late => End is DateTime end && Due is DateTime due && end > due;
    internal DateTime? SortKey(DateTime day, bool dueOnly = false) =>
        !dueOnly && On(day) ? (Plan < day.Date ? day.Date : Plan) : Due;

    internal TaskSchedule? Move(DateTime day, MovePart part, TimeSpan? time = null)
    {
        if (time is { } t && (t < TimeSpan.Zero || t >= TimeSpan.FromDays(1))) return null;
        var date = TodoItem.NormalizeWallClock(day).Date;
        if (part == MovePart.Deadline)
            return this with { Due = date + (time ?? Due?.TimeOfDay ?? TimeSpan.FromHours(9)) };
        if (Plan is not DateTime start || part == MovePart.Both && Due == null) return null;
        var target = date + (time ?? start.TimeOfDay);
        if (!new TimeBlock(target, Minutes).Valid) return null;
        try
        {
            return this with { Plan = target, Due = part == MovePart.Both ? Due + (target - start) : Due };
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    internal int MinutesOn(DateTime day)
    {
        if (!On(day) || Plan is not DateTime start) return 0;
        if (CarryDay is not DateTime next) return Minutes;
        int first = Math.Clamp((int)Math.Round((next - start).TotalMinutes), 0, Minutes);
        return day.Date == next ? Minutes - first : first;
    }

    internal string Range(DateTime day)
    {
        if (Plan is not DateTime at || End is not DateTime end) return "";
        if (day.Date > at.Date && CarryDay == day.Date)
            return Loc.Get("Time.FromYesterday") + " 00:00–" + end.ToString("HH:mm");
        var last = end.Date == at.Date ? end.ToString("HH:mm") :
            end.TimeOfDay == TimeSpan.Zero ? "24:00" : "24:00 · " + Loc.Get("Time.ToTomorrow");
        return at.ToString("HH:mm") + "–" + last;
    }

    static string Stamp(DateTime value) => value.ToString(value.Year == DateTime.Today.Year ? "MM/dd HH:mm" : "yyyy/MM/dd HH:mm");
    internal string Summary(bool lines = false)
    {
        string plan = Plan is DateTime start && End is DateTime end
            ? Loc.F("Time.Plan", Stamp(start) + "–" + (end.Date == start.Date ? end.ToString("HH:mm") : Stamp(end)))
            : Minutes > 0 ? Loc.F("P.Estimate", Minutes) : "";
        if (Due is not DateTime due) return plan;
        string deadline = Loc.F("P.Deadline", Stamp(due));
        return plan.Length == 0 ? deadline : plan + (lines ? Environment.NewLine : " · ") + deadline;
    }

    internal string Caption(DateTime date, bool dueOnly)
    {
        string plan = !dueOnly && On(date) ? Loc.F("Time.Plan", Range(date)) : "";
        string due = Due is DateTime d ? Loc.F("P.Deadline", d.Date == date.Date ? d.ToString("HH:mm") : Stamp(d)) : "";
        return plan.Length > 0 && due.Length > 0 ? plan + " · " + due : plan + due;
    }
}
