using TodoApp.Models;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal readonly record struct AgendaSlot(DateTime Start, DateTime End)
{
    internal int Minutes => Math.Max(0, (int)(End - Start).TotalMinutes);
    internal bool Hits(AgendaSlot other) => Start < other.End && End > other.Start;
    internal AgendaSlot Clip(AgendaSlot other) => new(Start > other.Start ? Start : other.Start, End < other.End ? End : other.End);
    internal AgendaSlot Inflate(TimeSpan gap) => new(Start.Ticks >= gap.Ticks ? Start - gap : DateTime.MinValue,
        End.Ticks <= DateTime.MaxValue.Ticks - gap.Ticks ? End + gap : DateTime.MaxValue);
}

internal sealed record DayLoad(DateTime Day, int Capacity, int Planned, int Reserved, int Remaining, int PeakGap,
    int Overlap, AgendaSlot[] Open, AgendaSlot[] Busy)
{
    internal int Outside => Math.Max(0, Planned - Reserved - Overlap);
    internal AgendaSlot? NextOpening(DateTime now)
    {
        if(now.Date!=Day)return null;
        var minute=CapacityPlanner.Minute(now);
        foreach(var slot in Open)
        {
            var start=slot.Start>minute?slot.Start:minute;
            if((slot.End-start).TotalMinutes>=1)return new AgendaSlot(start,slot.End);
        }
        return null;
    }
    public string Label => Day.ToString("ddd  M/d", System.Globalization.CultureInfo.GetCultureInfo(Loc.Lang == "en" ? "en-US" : "zh-CN"));
    public override string ToString() => Label + "   " + Planned + " / " + Capacity + " min";
}

internal sealed record TimeSuggestion(Guid Id, string Name, int Duration, DateTime? Due, DateTime? Start, bool Now, bool Risk)
{
    public string Estimate => Duration>0 ? $"{Duration} min" : T("未填时长","No estimate");
    internal string Reason => Duration <= 0 ? T("未填时长", "No estimate") :
        Start == null ? T("两周内缺少完整空档", "No intact slot in 14 days") :
        Risk ? T("预计超期", "Late by") + " " + Math.Ceiling((Start.Value.AddMinutes(Duration) - Due!.Value).TotalMinutes) + " min" :
        Now ? T("现在可完成", "Fits now") : T("可安排", "Available") + " " + Start.Value.ToString("MM-dd HH:mm");
    public override string ToString() => Name + "   ·   " + (Duration > 0 ? Duration + " min · " : "") + Reason;
}

internal sealed record CapacityPlanner(DayLoad[] Days, TimeSuggestion[] Candidates)
{
    static AgendaSlot[] Merge(IEnumerable<AgendaSlot> spans)
    {
        var merged = new List<AgendaSlot>();
        foreach (var part in spans.Where(p => p.Start < p.End).OrderBy(p => p.Start))
        {
            if (merged.Count == 0 || merged[^1].End < part.Start) merged.Add(part);
            else if (part.End > merged[^1].End) merged[^1] = merged[^1] with { End = part.End };
        }
        return merged.ToArray();
    }
    internal static DateTime Minute(DateTime now)
    {
        long rest = now.Ticks % TimeSpan.TicksPerMinute;
        return rest == 0 ? now : now.AddTicks(TimeSpan.TicksPerMinute - rest);
    }
    internal static DayLoad Measure(DateTime day, DateTime from, WorkHours hours, IReadOnlyList<AgendaSlot> planned)
    {
        var span = new AgendaSlot(day.Date, day.Date.AddDays(1));
        var work = hours.Slots(day.Date).Select(s => new AgendaSlot(s.Start, s.End)).ToArray();
        var scheduled = planned.Where(p => p.Hits(span)).Select(p => p.Clip(span)).ToArray();
        var busy = Merge(scheduled);
        var gap = TimeSpan.FromMinutes(hours.Buffer);
        var padded = Merge(planned.Where(p => p.Hits(span.Inflate(gap))).Select(p => p.Inflate(gap)));
        var open = new List<AgendaSlot>();
        int reserved = 0;
        foreach (var slot in work)
        {
            reserved += busy.Sum(p => p.Clip(slot).Minutes);
            var cursor = slot.Start > from ? slot.Start : from;
            foreach (var block in padded)
            {
                if (block.End <= cursor) continue;
                if (block.Start >= slot.End || cursor >= slot.End) break;
                if (block.Start > cursor) open.Add(new(cursor, block.Start));
                cursor = block.End;
            }
            if (cursor < slot.End) open.Add(new(cursor, slot.End));
        }
        int total = scheduled.Sum(b => b.Minutes);
        return new(day.Date, work.Sum(w => w.Minutes), total, reserved, open.Sum(w => w.Minutes),
            open.Count == 0 ? 0 : open.Max(w => w.Minutes), Math.Max(0, total - busy.Sum(w => w.Minutes)), open.ToArray(), busy);
    }

    internal static AgendaSlot[] Blocks(IEnumerable<TodoItem> items) => items
        .Where(t => !t.IsDone && t.PlanAt.HasValue && new TimeBlock(t.PlanAt.Value, t.EstimatedMinutes).Valid)
        .Select(t => new AgendaSlot(t.PlanAt!.Value, t.PlanAt.Value.AddMinutes(t.EstimatedMinutes))).ToArray();

    internal static CapacityPlanner Build(IEnumerable<TodoItem> items, WorkHours hours, DateTime now, int preferred = 0, int weekOffset = 0)
    {
        if (!hours.Valid) hours = new();
        var tasks = items.Where(t => !t.IsDone).ToArray();
        var blocks = Blocks(tasks);
        var from = Minute(now);
        var monday = now.Date.AddDays(-WorkHours.Index(now) + Math.Clamp(weekOffset, -52, 52) * 7);
        var days = Enumerable.Range(0, 7).Select(i => Measure(monday.AddDays(i), from, hours, blocks)).ToArray();
        DayLoad Load(DateTime date) => date >= monday && date < monday.AddDays(7)
            ? days[(date-monday).Days] : Measure(date,from,hours,blocks);
        var slots = Enumerable.Range(0, 14).SelectMany(i => Load(from.Date.AddDays(i)).Open).ToArray();
        var starts = new Dictionary<int, DateTime?>();
        var choices = new List<TimeSuggestion>();
        foreach (var t in tasks.Where(t => t.PlanAt == null).OrderBy(t => t.DueAt ?? DateTime.MaxValue).ThenByDescending(t => t.Priority))
        {
            int duration = t.EstimatedMinutes;
            if (!starts.TryGetValue(duration, out var start))
            {
                start = duration > 0 ? slots.Where(s => s.Minutes >= duration).Select(s => (DateTime?)s.Start).FirstOrDefault() : null;
                starts[duration] = start;
            }
            bool late = start != null && t.DueAt.HasValue && start.Value.AddMinutes(duration) > t.DueAt.Value;
            choices.Add(new(t.Id, t.Text, duration, t.DueAt, start, !late && start == from && (preferred == 0 || duration <= preferred), late));
        }
        return new(days, choices.ToArray());
    }
}

internal sealed record WeekProposal(DateTime From, WorkHours Hours, TimeSuggestion[] Rows)
{
    internal bool Feasible => Rows.Length > 0 && Rows.All(r => r.Start.HasValue && !r.Risk);
    internal bool Adjusted { get; init; }
    internal bool SearchLimited { get; init; }

    internal static WeekProposal Create(IEnumerable<TodoItem> source, IEnumerable<Guid> selected, WorkHours hours, DateTime now)
    {
        var items = source.Where(t => !t.IsDone).ToArray();
        var keys = selected.ToHashSet();
        var candidates = items.Where(t => keys.Contains(t.Id) && t.PlannedStart == null)
            .OrderBy(t => t.DueAt ?? DateTime.MaxValue).ThenByDescending(t => t.Priority).ToArray();
        if (keys.Count != candidates.Length || candidates.Select(t => t.Id).Distinct().Count() != keys.Count)
            return new(now, hours, []);
        var blocks = CapacityPlanner.Blocks(items);
        var from = CapacityPlanner.Minute(now);
        if (!hours.Valid) hours = new();
        var openings = Enumerable.Range(0, 14).SelectMany(i =>
            CapacityPlanner.Measure(from.Date.AddDays(i), from, hours, blocks).Open).ToArray();
        var buffer = TimeSpan.FromMinutes(hours.Buffer);
        var preferred = new WeekProposal(now, hours, Pack(candidates));
        int longestGap = openings.Length == 0 ? 0 : openings.Max(g => g.Minutes);
        if (preferred.Feasible || candidates.Length < 2 ||
            candidates.Any(t => t.EstimatedMinutes <= 0 || t.EstimatedMinutes > longestGap))
            return preferred;

        // A deadline-first allocation can strand a long task in a short gap. Try filling
        // the largest slots first, then explore chronological orders for smaller batches.
        var longest = Pack(candidates.OrderByDescending(t => t.EstimatedMinutes));
        if (longest.All(r => r.Start.HasValue && !r.Risk))
            return new(now, hours, longest.OrderBy(r => r.Start).ToArray()) { Adjusted = true };
        if (candidates.Length > 20) return preferred with { SearchLimited = true };
        var solver = new SlotSearch(candidates, openings, from, buffer);
        return solver.TrySchedule(out var schedule)
            ? new(now, hours, schedule) { Adjusted = true }
            : preferred with { SearchLimited = solver.Limited };

        TimeSuggestion[] Pack(IEnumerable<TodoItem> tasks)
        {
            var available = new List<AgendaSlot>(openings);
            var rows = new List<TimeSuggestion>(candidates.Length);
            foreach (var task in tasks)
            {
                int minutes = task.EstimatedMinutes;
                int at = minutes > 0 ? available.FindIndex(r => r.Minutes >= minutes) : -1;
                DateTime? start = at < 0 ? null : available[at].Start;
                bool late = start.HasValue && task.DueAt is DateTime due && start.Value.AddMinutes(minutes) > due;
                rows.Add(new(task.Id,task.Text,minutes,task.DueAt,start,!late && start==from,late));
                if (start is not DateTime scheduled || late) continue;
                var blocked = new AgendaSlot(scheduled,scheduled.AddMinutes(minutes)).Inflate(buffer);
                // A reservation may reach across a brief break into an adjacent slot.
                for (int i=at-1; i>=0 && available[i].End>blocked.Start; i--)
                {
                    if (available[i].Start>=blocked.Start) { available.RemoveAt(i); at--; }
                    else available[i] = available[i] with { End=blocked.Start };
                }
                while (at<available.Count && available[at].Start<blocked.End)
                {
                    if (available[at].End<=blocked.End) available.RemoveAt(at);
                    else { available[at] = available[at] with { Start=blocked.End }; break; }
                }
            }
            return rows.ToArray();
        }
    }

    // All candidates can start at the same earliest minute. For any fixed order it is
    // sufficient to try the earliest available placement of each successive task.
    sealed class SlotSearch(TodoItem[] tasks, AgendaSlot[] gaps, DateTime from, TimeSpan buffer)
    {
        readonly Dictionary<int, DateTime> _earliest = [];
        readonly TimeSuggestion[] _plan = new TimeSuggestion[tasks.Length];
        int _remaining = 180_000;
        internal bool Limited => _remaining < 0;

        internal bool TrySchedule(out TimeSuggestion[] plan)
        {
            bool ok = Fill((1 << tasks.Length) - 1, from, 0);
            plan = ok ? _plan : [];
            return ok;
        }

        bool Fill(int pending, DateTime cursor, int depth)
        {
            if (pending == 0) return true;
            if (--_remaining < 0 || _earliest.TryGetValue(pending, out var visited) && visited <= cursor) return false;
            _earliest[pending] = cursor;
            Span<(int Index, int Options, DateTime Start)> order = stackalloc (int,int,DateTime)[tasks.Length];
            int count = 0;
            for (int i = 0; i < tasks.Length; i++)
            {
                if ((pending & (1 << i)) == 0) continue;
                var task = tasks[i];
                int minutes = task.EstimatedMinutes;
                var due = task.DueAt ?? DateTime.MaxValue;
                int choices = 0;
                var first = DateTime.MinValue;
                foreach (var gap in gaps)
                {
                    if (--_remaining < 0) return false;
                    if (gap.Start >= due) break;
                    var start = gap.Start < cursor ? cursor : gap.Start;
                    if ((gap.End - start).TotalMinutes < minutes || (due - start).TotalMinutes < minutes) continue;
                    if (choices++ == 0) first = start;
                }
                if (choices == 0) return false;
                int at = count++;
                while (at > 0 && order[at-1].Options > choices)
                {
                    order[at] = order[at-1];
                    at--;
                }
                order[at] = (i,choices,first);
            }
            foreach (var (index,_,start) in order[..count])
            {
                var task = tasks[index];
                if (Fill(pending & ~(1 << index), start.AddMinutes(task.EstimatedMinutes) + buffer, depth+1))
                {
                    _plan[depth] = new(task.Id,task.Text,task.EstimatedMinutes,task.DueAt,start,start==from,false);
                    return true;
                }
                if (Limited) return false;
            }
            return false;
        }
    }
}
