using System.Globalization;
using System.IO;
using TodoApp.Models;

namespace TodoApp.Services;

internal sealed record FocusEntry(DateTimeOffset Start, DateTimeOffset End, Guid? TaskId, string Workspace);
internal sealed record FocusTotal(string Name, TimeSpan Plan, TimeSpan Actual)
{
    public string Planned => Format(Plan);
    public string Logged => Format(Actual);
    static string Format(TimeSpan duration) => duration.TotalSeconds is > 0 and < 60
        ? Loc.F("Week.Sec", Math.Max(1, (int)duration.TotalSeconds))
        : Loc.F("Week.Min", (int)Math.Round(duration.TotalMinutes));
}

internal static class FocusHistory
{
    internal static DateTime Monday(DateTime day) => day.Date.AddDays(-WorkHours.Index(day));

    static LocalRecord<List<FocusEntry>> Read(DateTime monday)
    {
        var key = "focus-" + monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var store = new LocalRecord<List<FocusEntry>>(key, JournalContext.Default.ListFocusEntry);
        if (store.Value.Any(x => x == null || x.Workspace == null || x.Start >= x.End ||
            x.End - x.Start > TimeSpan.FromHours(2) || Monday(x.Start.Date) != monday))
            throw new InvalidDataException("Invalid focus entry.");
        return store;
    }

    internal static IReadOnlyList<FocusEntry> Get(DateTime day) => Read(Monday(day)).Value;
    internal static void Clear(DateTime day, IReadOnlyList<FocusEntry> displayed)
    {
        var store = Read(Monday(day));
        if (!store.Value.SequenceEqual(displayed)) throw new IOException("The week has changed.");
        store.Save([]);
    }

    internal static void Append(FocusEntry segment)
    {
        if (segment.End <= segment.Start || segment.End - segment.Start > TimeSpan.FromHours(2)) return;
        var start = segment.Start;
        var end = segment.End.ToOffset(start.Offset);
        while (start < end)
        {
            var week = Monday(start.Date);
            var limit = new DateTimeOffset(week.AddDays(7), start.Offset);
            var stop = end < limit ? end : limit;
            var store = Read(week);
            store.Save([.. store.Value, segment with { Start = start, End = stop }]);
            start = stop;
        }
    }

    internal static string WorkspaceFor(TodoItem? item, IReadOnlyList<LaunchWorkspace> projects,
        IReadOnlyList<SmartList> lists, string? active)
    {
        if (item == null) return "";
        if (!string.IsNullOrWhiteSpace(item.ProjectId)) return item.ProjectId;
        string? best = null;
        bool pinned = false;
        foreach (var project in projects)
        {
            var list = lists.FirstOrDefault(x => x.Id == project.SmartListId);
            bool linked = project.Note != null && item.Sources().Any(n =>
                string.Equals(n.FilePath, project.Note.FilePath, StringComparison.OrdinalIgnoreCase));
            if (!linked && (list == null || string.IsNullOrWhiteSpace(list.Query) && active != project.Id ||
                !TodoQuery.MatchesTerms(item, TodoQuery.SplitTerms(list.Query)))) continue;
            if (project.Id == active) return project.Id;
            if (best == null || project.Pinned && !pinned) { best = project.Id; pinned = project.Pinned; }
        }
        return best ?? "";
    }

    internal static List<FocusTotal> Summarize(DateTime day, IEnumerable<TodoItem> tasks, IReadOnlyList<FocusEntry> entries,
        IReadOnlyList<LaunchWorkspace> projects, IReadOnlyList<SmartList> lists, string? active)
    {
        var first = Monday(day);
        var last = first.AddDays(7);
        var totals = new Dictionary<string, (TimeSpan Plan, TimeSpan Actual)>();
        var assigned = new Dictionary<Guid, string>();
        foreach (var entry in entries)
        {
            var id = entry.Workspace;
            var total = totals.GetValueOrDefault(id);
            totals[id] = (total.Plan, total.Actual + (entry.End - entry.Start));
            if (entry.TaskId is Guid key) assigned.TryAdd(key, id);
        }
        foreach (var item in tasks)
        {
            if (item.PlanAt is not DateTime start || start >= last) continue;
            var end = start.AddMinutes(item.EstimatedMinutes);
            if (end <= first) continue;
            var id = assigned.TryGetValue(item.Id, out var prior) ? prior : WorkspaceFor(item, projects, lists, active);
            var duration = (end < last ? end : last) - (start > first ? start : first);
            var total = totals.GetValueOrDefault(id);
            totals[id] = (total.Plan + duration, total.Actual);
        }
        string Name(string key) => key.Length == 0 ? Loc.Get("Week.General") :
            projects.FirstOrDefault(p => p.Id == key)?.Name ?? Loc.Get("Week.Past");
        var rows = totals.OrderByDescending(v => v.Value.Actual).ThenByDescending(v => v.Value.Plan)
            .Select(x => new FocusTotal(Name(x.Key), x.Value.Plan, x.Value.Actual)).ToList();
        rows.Insert(0, new(Loc.Get("Week.Total"), TimeSpan.FromTicks(rows.Sum(r => r.Plan.Ticks)),
            TimeSpan.FromTicks(rows.Sum(r => r.Actual.Ticks))));
        return rows;
    }
}
