using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

public enum TodoStatusFilter
{
    All = 0,
    Active = 1,
    Done = 2,
}

public enum TodoQuickFilter
{
    None = 0,
    Today = 1,
    Overdue = 2,
}

public enum TodoSortMode
{
    Manual = 0,
    Priority = 1,
    DueAt = 2,
    CreatedAt = 3,
}

public sealed record TodoQueryOptions(
    TodoStatusFilter Status = TodoStatusFilter.All,
    TodoQuickFilter Quick = TodoQuickFilter.None,
    string? Search = null,
    TodoSortMode Sort = TodoSortMode.Manual);

public readonly record struct TodoStatusCounts(int All, int Active, int Done, int RootTotal, int RootDone);

/// <summary>
/// 纯业务查询/排序/统计/重复周期逻辑（无任何 WPF UI 依赖，可直接单元测试）。
/// </summary>
public static class TodoQuery
{
    public static bool MatchesNode(TodoItem item, TodoQueryOptions options, DateTime now)
    {
        if (options.Status == TodoStatusFilter.Active && item.IsDone) return false;
        if (options.Status == TodoStatusFilter.Done && !item.IsDone) return false;

        switch (options.Quick)
        {
            case TodoQuickFilter.Today:
                if (item.DueAt is not DateTime td || td.Date != now.Date) return false;
                break;
            case TodoQuickFilter.Overdue:
                if (item.IsDone || item.DueAt is not DateTime od || od >= now) return false;
                break;
        }

        if (!string.IsNullOrWhiteSpace(options.Search))
        {
            var q = options.Search.Trim();
            bool hitText = item.Text?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false;
            bool hitDetails = item.Details?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false;
            if (!hitText && !hitDetails) return false;
        }

        return true;
    }

    public static bool TreeMatches(TodoItem item, TodoQueryOptions options, DateTime now)
    {
        if (MatchesNode(item, options, now)) return true;
        foreach (var c in item.Children)
        {
            if (TreeMatches(c, options, now)) return true;
        }
        return false;
    }

    public static List<TodoItem> Apply(IEnumerable<TodoItem> roots, TodoQueryOptions options, DateTime now) =>
        Apply(roots, static item => item, options, now);

    public static List<T> Apply<T>(IEnumerable<T> roots, Func<T, TodoItem> itemOf, TodoQueryOptions options, DateTime now)
    {
        var matched = new List<(T Row, TodoItem Item, int Index)>();
        int idx = 0;
        foreach (var row in roots)
        {
            var item = itemOf(row);
            if (TreeMatches(item, options, now))
                matched.Add((row, item, idx));
            idx++;
        }

        if (options.Sort != TodoSortMode.Manual && matched.Count > 1)
        {
            matched.Sort((a, b) => CompareItems(a.Item, a.Index, b.Item, b.Index, options.Sort));
        }

        var result = new List<T>(matched.Count);
        foreach (var entry in matched)
            result.Add(entry.Row);
        return result;
    }

    static int CompareItems(TodoItem a, int idxA, TodoItem b, int idxB, TodoSortMode sort)
    {
        int cmp;
        switch (sort)
        {
            case TodoSortMode.Priority:
                cmp = b.Priority.CompareTo(a.Priority);
                if (cmp != 0) return cmp;
                cmp = (a.DueAt ?? DateTime.MaxValue).CompareTo(b.DueAt ?? DateTime.MaxValue);
                if (cmp != 0) return cmp;
                break;
            case TodoSortMode.DueAt:
                cmp = (a.DueAt ?? DateTime.MaxValue).CompareTo(b.DueAt ?? DateTime.MaxValue);
                if (cmp != 0) return cmp;
                cmp = b.Priority.CompareTo(a.Priority);
                if (cmp != 0) return cmp;
                break;
            case TodoSortMode.CreatedAt:
                cmp = b.CreatedAt.CompareTo(a.CreatedAt);
                if (cmp != 0) return cmp;
                break;
        }
        return idxA.CompareTo(idxB);
    }

    /// <summary>统计与当前筛选/搜索口径完全一致的各状态数量及根完成度</summary>
    public static TodoStatusCounts CountStats<T>(
        IEnumerable<T> roots,
        Func<T, TodoItem> itemOf,
        TodoQuickFilter quick,
        string? search,
        DateTime now)
    {
        var optAll = new TodoQueryOptions(TodoStatusFilter.All, quick, search);
        var optActive = new TodoQueryOptions(TodoStatusFilter.Active, quick, search);
        var optDone = new TodoQueryOptions(TodoStatusFilter.Done, quick, search);

        int all = 0, active = 0, done = 0, rootTotal = 0, rootDone = 0;
        foreach (var row in roots)
        {
            var item = itemOf(row);
            rootTotal++;
            if (item.IsDone) rootDone++;
            if (TreeMatches(item, optAll, now)) all++;
            if (TreeMatches(item, optActive, now)) active++;
            if (TreeMatches(item, optDone, now)) done++;
        }
        return new TodoStatusCounts(all, active, done, rootTotal, rootDone);
    }

    public static TodoStatusCounts CountStats(
        IEnumerable<TodoItem> roots,
        TodoQuickFilter quick,
        string? search,
        DateTime now) => CountStats(roots, static item => item, quick, search, now);

    /// <summary>计算重复待办的下一期截止时间；monthlyAnchorDay 为每月重复的锚日（0=未记录，沿用旧行为）</summary>
    public static DateTime ComputeNextDue(DateTime? currentDue, TodoRecurrence recurrence, DateTime today, int monthlyAnchorDay = 0)
    {
        var baseDay = today.Date;
        var anchor = currentDue ?? baseDay.AddHours(9);
        var time = anchor.TimeOfDay;

        switch (recurrence)
        {
            case TodoRecurrence.Daily:
            {
                var next = anchor.AddDays(1);
                return next.Date <= baseDay ? baseDay.AddDays(1).Add(time) : next;
            }
            case TodoRecurrence.Workdays:
            {
                var start = anchor.Date < baseDay ? baseDay : anchor.Date;
                var next = start.AddDays(1).Add(time);
                while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                    next = next.AddDays(1);
                return next;
            }
            case TodoRecurrence.Weekly:
            {
                int k = 1;
                DateTime next;
                do
                {
                    next = anchor.AddDays(7 * k++);
                }
                while (next.Date <= baseDay);
                return next;
            }
            case TodoRecurrence.Monthly when monthlyAnchorDay > 0:
                // 以原始锚日为准，而不是以被短月钳制过的上一期截止日为锚
                return NextMonthlyByAnchor(anchor, Math.Min(monthlyAnchorDay, 31), time, baseDay);
            case TodoRecurrence.Monthly:
            {
                int k = 1;
                DateTime next;
                do
                {
                    next = anchor.AddMonths(k++);
                }
                while (next.Date <= baseDay);
                return next;
            }
            default:
                return anchor;
        }
    }

    /// <summary>按锚日推算每月重复的下一期：目标月取「锚日与当月天数取小」，一直推到今天之后</summary>
    static DateTime NextMonthlyByAnchor(DateTime anchor, int anchorDay, TimeSpan time, DateTime baseDay)
    {
        var monthStart = anchor.Date.AddDays(1 - anchor.Day);
        for (int k = 1; ; k++)
        {
            var target = monthStart.AddMonths(k);
            var next = target.AddDays(Math.Min(anchorDay, DateTime.DaysInMonth(target.Year, target.Month)) - 1).Add(time);
            if (next.Date > baseDay) return next;
        }
    }

    /// <summary>
    /// 同步每月重复的锚日：首次同时具备「每月」周期与截止日期时记下 DueAt.Day（之后不再改动，短月钳制过的下一期沿用原锚日）；
    /// 换成其它周期则清掉。旧数据没有锚日时保持既有行为，除非用户重新设置周期或截止时间。
    /// </summary>
    public static void SyncMonthlyAnchorDay(TodoItem item)
    {
        if (item.Recurrence != TodoRecurrence.Monthly)
        {
            item.MonthlyAnchorDay = 0;
            return;
        }
        if (item.MonthlyAnchorDay == 0 && item.DueAt is { } d)
            item.MonthlyAnchorDay = d.Day;
    }

    /// <summary>生成下一期未完成待办（保留文本、详情、优先级、提醒与子任务结构）</summary>
    public static TodoItem CreateNextOccurrence(TodoItem completed, DateTime today)
    {
        return new TodoItem
        {
            Id = Guid.NewGuid(),
            Text = completed.Text,
            Details = completed.Details,
            IsDone = false,
            Priority = completed.Priority,
            DueAt = ComputeNextDue(completed.DueAt, completed.Recurrence, today, completed.MonthlyAnchorDay),
            Remind = completed.Remind,
            Recurrence = completed.Recurrence,
            RecurrenceSpawned = false,
            MonthlyAnchorDay = completed.MonthlyAnchorDay,
            CreatedAt = DateTime.Now,
            CompletedAt = null,
            Children = completed.Children.Select(CloneSubtaskReset).ToList(),
        };
    }

    static TodoItem CloneSubtaskReset(TodoItem src) => new()
    {
        Id = Guid.NewGuid(),
        Text = src.Text,
        Details = src.Details,
        IsDone = false,
        Priority = src.Priority,
        DueAt = null,
        Remind = false,
        Recurrence = TodoRecurrence.None,
        RecurrenceSpawned = false,
        CreatedAt = DateTime.Now,
        CompletedAt = null,
        Children = src.Children.Select(CloneSubtaskReset).ToList(),
    };

    public static string RecurrenceLabel(TodoRecurrence recurrence) => recurrence switch
    {
        TodoRecurrence.Daily => Loc.Get("Todo.RecurrenceDaily"),
        TodoRecurrence.Workdays => Loc.Get("Todo.RecurrenceWorkdays"),
        TodoRecurrence.Weekly => Loc.Get("Todo.RecurrenceWeekly"),
        TodoRecurrence.Monthly => Loc.Get("Todo.RecurrenceMonthly"),
        _ => Loc.Get("Todo.RecurrenceNone"),
    };

    /// <summary>
    /// 计算下一次需要唤醒提醒计时器的时间点（null 表示无需计时：无截止任务或窗口不可见且无待触发提醒）。
    /// windowVisible=true 时同时考虑可见胶囊的逾期切换和跨零点相对日期刷新。
    /// </summary>
    public static DateTime? ComputeNextReminderWake(
        IEnumerable<TodoItem> roots,
        IReadOnlySet<Guid> notified,
        DateTime now,
        bool windowVisible)
    {
        DateTime? nextWake = null;
        bool anyWithDue = false;

        void Scan(IReadOnlyList<TodoItem> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (item.DueAt is DateTime due)
                {
                    anyWithDue = true;
                    if (!item.IsDone)
                    {
                        if (item.Remind && !notified.Contains(item.Id))
                        {
                            if (nextWake == null || due < nextWake.Value)
                                nextWake = due;
                        }
                        else if (windowVisible && due >= now)
                        {
                            // IsOverdue 严格判断 d < DateTime.Now，到点后延后 50ms 触发胶囊变红
                            var overdueAt = due.AddMilliseconds(50);
                            if (nextWake == null || overdueAt < nextWake.Value)
                                nextWake = overdueAt;
                        }
                    }
                }
                if (item.Children is { Count: > 0 } children)
                    Scan(children);
            }
        }

        if (roots is IReadOnlyList<TodoItem> rootList)
        {
            Scan(rootList);
        }
        else
        {
            foreach (var r in roots)
            {
                if (r.DueAt is DateTime due)
                {
                    anyWithDue = true;
                    if (!r.IsDone)
                    {
                        if (r.Remind && !notified.Contains(r.Id))
                        {
                            if (nextWake == null || due < nextWake.Value)
                                nextWake = due;
                        }
                        else if (windowVisible && due >= now)
                        {
                            var overdueAt = due.AddMilliseconds(50);
                            if (nextWake == null || overdueAt < nextWake.Value)
                                nextWake = overdueAt;
                        }
                    }
                }
                if (r.Children is { Count: > 0 } children)
                    Scan(children);
            }
        }

        if (!anyWithDue) return null;
        if (!windowVisible) return nextWake;

        var midnight = now.Date.AddDays(1).AddSeconds(1);
        return nextWake == null || midnight < nextWake.Value ? midnight : nextWake;
    }

    public static (TodoStatusFilter Status, TodoQuickFilter Quick) ParseTodoFilter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (TodoStatusFilter.All, TodoQuickFilter.None);

        var status = TodoStatusFilter.All;
        var quick = TodoQuickFilter.None;
        foreach (var part in value.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "all": status = TodoStatusFilter.All; break;
                case "active": status = TodoStatusFilter.Active; break;
                case "done": status = TodoStatusFilter.Done; break;
                case "today": quick = TodoQuickFilter.Today; break;
                case "overdue": quick = TodoQuickFilter.Overdue; break;
            }
        }
        return (status, quick);
    }

    public static string FormatTodoFilter(TodoStatusFilter status, TodoQuickFilter quick)
    {
        var s = status switch
        {
            TodoStatusFilter.Active => "active",
            TodoStatusFilter.Done => "done",
            _ => "all",
        };
        var q = quick switch
        {
            TodoQuickFilter.Today => "today",
            TodoQuickFilter.Overdue => "overdue",
            _ => null,
        };
        if (q == null) return s;
        return status == TodoStatusFilter.All ? q : $"{s}+{q}";
    }

    public static TodoSortMode ParseTodoSort(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "priority" => TodoSortMode.Priority,
        "due" or "dueat" => TodoSortMode.DueAt,
        "created" or "createdat" => TodoSortMode.CreatedAt,
        _ => TodoSortMode.Manual,
    };

    public static string FormatTodoSort(TodoSortMode sort) => sort switch
    {
        TodoSortMode.Priority => "priority",
        TodoSortMode.DueAt => "due",
        TodoSortMode.CreatedAt => "created",
        _ => "manual",
    };
}
