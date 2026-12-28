using System.Collections.ObjectModel;

namespace TodoApp.Services;

internal readonly record struct DailyFocus(TodoViewModel? Next, int Completed, int Pending)
{
    public int Total => Completed + Pending;
    public double Fraction => Total == 0 ? 0 : (double)Completed / Total;

    // Include unscheduled work and overdue tasks. A future recurrence stays out of today's queue.
    public static DailyFocus From(ObservableCollection<TodoViewModel> roots, DateTime today,
        TodoQueryOptions? scope = null, DateTime? asOf = null)
    {
        TodoViewModel? next = null;
        var terms = TodoQuery.SplitTerms(scope?.Search);
        int done = 0, pending = 0;
        void Visit(TodoViewModel row)
        {
            bool included = scope == null || TodoQuery.MatchNode(row.Item, scope, asOf ?? today, terms);
            if (row.IsDone && included)
            {
                if (scope != null || row.CompletedAt?.Date == today) done++;
            }
            else if (included && (scope != null || NextAt(row) is not DateTime due || due.Date <= today))
            {
                pending++;
                if (next == null || Precedes(row, next)) next = row;
            }
            for (int i = 0; i < row.Children.Count; i++) Visit(row.Children[i]);
        }
        for (int i = 0; i < roots.Count; i++) Visit(roots[i]);
        return new(next, done, pending);
    }

    internal static DateTime? NextAt(TodoViewModel row) =>
        row.Item.PlanAt is DateTime start && (row.DueAt == null || start < row.DueAt) ? start : row.DueAt;

    static bool Precedes(TodoViewModel a, TodoViewModel b)
    {
        int cmp = (NextAt(a) ?? DateTime.MaxValue).CompareTo(NextAt(b) ?? DateTime.MaxValue);
        return cmp < 0 || cmp == 0 && a.Priority > b.Priority;
    }
}

// UTC deadlines survive sleep and DST changes; no clock ticks are counted as elapsed time.
internal sealed class FocusSession
{
    public Guid? TaskId { get; private set; }
    public string Title { get; private set; } = "";
    public DateTimeOffset? Deadline { get; private set; }
    public TimeSpan Duration { get; private set; }
    public bool Running => Deadline.HasValue;
    public bool Paused => !Running && _remaining > TimeSpan.Zero;
    public bool Active => Running || Paused;
    public bool Finished { get; private set; }
    TimeSpan _remaining;

    public void Start(TodoViewModel? task, int minutes, DateTimeOffset now)
    {
        TaskId = task?.Id;
        Title = task?.Text ?? "";
        Duration = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 120));
        Deadline = now + Duration;
        _remaining = TimeSpan.Zero;
        Finished = false;
    }

    public TimeSpan Remaining(DateTimeOffset now)
    {
        if (Deadline is not { } due) return _remaining;
        return TimeSpan.FromTicks(Math.Clamp((due - now).Ticks, 0, Duration.Ticks));
    }

    public void Pause(DateTimeOffset now)
    {
        if (!Running || Tick(now)) return;
        _remaining = Remaining(now);
        Deadline = null;
    }

    public void Resume(DateTimeOffset now)
    {
        if (Paused) Deadline = now + _remaining;
    }

    public bool Tick(DateTimeOffset now)
    {
        if (!Running || Remaining(now) > TimeSpan.Zero) return false;
        Deadline = null;
        _remaining = TimeSpan.Zero;
        Finished = true;
        return true;
    }

    public void Stop()
    {
        Deadline = null;
        TaskId = null;
        Title = "";
        _remaining = TimeSpan.Zero;
        Finished = false;
    }
}
