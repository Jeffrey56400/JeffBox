using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
    Upcoming = 3,
    Tomorrow = 4,
    Unscheduled = 5,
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
/// 纯业务查询/排序/统计/重复周期/提醒调度/复盘生成逻辑（无任何 WPF UI 依赖，可直接单元测试）。
/// </summary>
public static partial class TodoQuery
{
    public static readonly int[] RemindAdvancePresets = [0, 5, 15, 30, 60];

    [GeneratedRegex(@"!\[[^\]]*\]\(([^)\s]+)\)")]
    private static partial Regex HasImageRef();

    internal static string[] SplitTerms(string? query) => string.IsNullOrWhiteSpace(query)
        ? [] : query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static bool MatchesNode(TodoItem item, TodoQueryOptions options, DateTime now) =>
        MatchNode(item, options, now, SplitTerms(options.Search));

    internal static bool MatchNode(TodoItem item, TodoQueryOptions options, DateTime now, string[] terms)
    {
        if (options.Status == TodoStatusFilter.Active && item.IsDone) return false;
        if (options.Status == TodoStatusFilter.Done && !item.IsDone) return false;

        switch (options.Quick)
        {
            case TodoQuickFilter.Tomorrow:
                var tomorrow = SafeAddDaysDate(now.Date, 1);
                if (tomorrow <= now.Date || !TaskSchedule.From(item).Includes(tomorrow)) return false;
                break;
            case TodoQuickFilter.Unscheduled:
                if (item.DueAt.HasValue || item.PlanAt.HasValue) return false;
                break;
            case TodoQuickFilter.Today:
                if (!TaskSchedule.From(item).Includes(now.Date)) return false;
                break;
            case TodoQuickFilter.Overdue:
                if (item.IsDone || item.DueAt is not DateTime od || od >= now) return false;
                break;
            case TodoQuickFilter.Upcoming:
            {
                var maxDate = SafeAddDaysDate(now.Date, 7);
                if ((item.DueAt is not DateTime ud || ud.Date <= now.Date || ud.Date > maxDate) &&
                    (item.PlanAt is not DateTime p || p.Date > maxDate || (TaskSchedule.From(item).CarryDay ?? p.Date) <= now.Date)) return false;
                break;
            }
        }

        return terms.Length==0 || MatchesTerms(item,terms);
    }

    internal static bool MatchesTerms(TodoItem item, string[] tokens)
    {
        foreach (var term in tokens)
            if (!MatchesSearchToken(item, term)) return false;
        return true;
    }

    static bool MatchesSearchToken(TodoItem item, string token)
    {
        var text = item.Text ?? "";
        var details = item.Details ?? "";

        // 1) #标签 算子：匹配标题或备注中的 #标签
        if (token.Length > 1 && token[0] == '#')
        {
            return text.Contains(token, StringComparison.OrdinalIgnoreCase)
                || details.Contains(token, StringComparison.OrdinalIgnoreCase);
        }

        // 2) !高 / !中 / !低 / !无 或 !p3 / !p2 / !p1 / !p0 优先级算子
        if (token.Length > 1 && token[0] == '!' && TodoQuickParse.TryParsePriorityToken(token, out var expectedPri))
        {
            return item.Priority == expectedPri;
        }

        // 3) has:img / has:sub 结构算子
        if (token.Equals("has:img", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("has:image", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrEmpty(details) && HasImageRef().IsMatch(details);
        }

        if (token.Equals("has:sub", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("has:subs", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("has:subtask", StringComparison.OrdinalIgnoreCase))
        {
            return item.Children is { Count: > 0 };
        }

        // 4) 字面子串或标题拼音首字母/子序列匹配
        if (text.Contains(token, StringComparison.OrdinalIgnoreCase) ||
            details.Contains(token, StringComparison.OrdinalIgnoreCase))
            return true;

        // Initials contain only ASCII letters and digits. Avoid constructing them on a literal CJK miss.
        foreach (char c in token)
            if (!char.IsAsciiLetterOrDigit(char.ToLowerInvariant(c))) return false;
        var (pyInitials, wordInitials, hasCjk) = item.GetCachedSearchInitials();
        return hasCjk
            ? Pinyin.ScoreSubsequence(token, pyInitials).HasValue
            : Pinyin.ScoreSubsequence(token, wordInitials).HasValue;
    }

    public static bool TreeMatches(TodoItem item, TodoQueryOptions options, DateTime now) =>
        MatchTree(item,options,now,SplitTerms(options.Search));

    static bool MatchTree(TodoItem item, TodoQueryOptions options, DateTime now, string[] terms)
    {
        if (MatchNode(item, options, now, terms)) return true;
        foreach (var c in item.Children)
        {
            if (MatchTree(c, options, now, terms)) return true;
        }
        return false;
    }

    public static List<TodoItem> Apply(IEnumerable<TodoItem> roots, TodoQueryOptions options, DateTime now) =>
        Apply(roots, static item => item, options, now);

    public static List<T> Apply<T>(IEnumerable<T> roots, Func<T, TodoItem> itemOf, TodoQueryOptions options, DateTime now)
    {
        var terms = SplitTerms(options.Search);
        if (options.Sort == TodoSortMode.Manual)
        {
            var rows = new List<T>();
            foreach (var row in roots)
                if (MatchTree(itemOf(row), options, now, terms)) rows.Add(row);
            return rows;
        }
        var matched = new List<(T Row, TodoItem Item, int Index)>();
        int idx = 0;
        foreach (var row in roots)
        {
            var item = itemOf(row);
            if (MatchTree(item, options, now, terms))
                matched.Add((row, item, idx));
            idx++;
        }

        if (matched.Count > 1)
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
        var terms = SplitTerms(search);
        var optActive = new TodoQueryOptions(TodoStatusFilter.Active, quick, search);
        var optDone = new TodoQueryOptions(TodoStatusFilter.Done, quick, search);

        int all = 0, active = 0, done = 0, rootTotal = 0, rootDone = 0;
        foreach (var row in roots)
        {
            var item = itemOf(row);
            rootTotal++;
            if (item.IsDone) rootDone++;
            bool pending = MatchTree(item, optActive, now, terms);
            bool complete = MatchTree(item, optDone, now, terms);
            if (pending || complete) all++;
            if (pending) active++;
            if (complete) done++;
        }
        return new TodoStatusCounts(all, active, done, rootTotal, rootDone);
    }

    public static TodoStatusCounts CountStats(
        IEnumerable<TodoItem> roots,
        TodoQuickFilter quick,
        string? search,
        DateTime now) => CountStats(roots, static item => item, quick, search, now);

    static DateTime SafeAddDaysDate(DateTime dateOnly, int days)
    {
        int maxDays = (DateTime.MaxValue.Date - dateOnly.Date).Days;
        if (days >= maxDays) return DateTime.MaxValue.Date;
        return dateOnly.Date.AddDays(days);
    }

    static DateTime ClampMaxWithTime(TimeSpan time) =>
        DateTime.SpecifyKind(DateTime.MaxValue.Date.Add(time), DateTimeKind.Unspecified);

    static bool TryAddDaysClamped(DateTime dt, int days, TimeSpan time, out DateTime result)
    {
        int maxDays = (DateTime.MaxValue.Date - dt.Date).Days;
        if (days > maxDays)
        {
            result = ClampMaxWithTime(time);
            return false;
        }
        result = DateTime.SpecifyKind(dt.Date.AddDays(days).Add(time), DateTimeKind.Unspecified);
        return true;
    }

    static bool TryAddMonthsClamped(DateTime dt, int months, TimeSpan time, out DateTime result)
    {
        int totalMonths = (dt.Year - 1) * 12 + (dt.Month - 1) + months;
        const int maxTotalMonths = (9999 - 1) * 12 + (12 - 1);
        if (totalMonths > maxTotalMonths)
        {
            result = ClampMaxWithTime(time);
            return false;
        }
        result = DateTime.SpecifyKind(dt.AddMonths(months), DateTimeKind.Unspecified);
        return true;
    }

    /// <summary>计算重复待办的下一期截止时间；monthlyAnchorDay 为每月重复的锚日（0=未记录，沿用旧行为）；溢出 9999-12-31 时安全钳制</summary>
    public static DateTime ComputeNextDue(DateTime? currentDue, TodoRecurrence recurrence, DateTime today, int monthlyAnchorDay = 0)
    {
        var baseDay = DateTime.SpecifyKind(today.Date, DateTimeKind.Unspecified);
        var anchor = TodoItem.NormalizeWallClock(currentDue) ?? baseDay.AddHours(9);
        var time = anchor.TimeOfDay;

        switch (recurrence)
        {
            case TodoRecurrence.Daily:
            {
                if (!TryAddDaysClamped(anchor, 1, time, out var next))
                    return next;
                if (next.Date <= baseDay)
                {
                    TryAddDaysClamped(baseDay, 1, time, out next);
                }
                return next;
            }
            case TodoRecurrence.Workdays:
            {
                var start = anchor.Date < baseDay ? baseDay : anchor.Date;
                if (!TryAddDaysClamped(start, 1, time, out var next))
                    return next;
                while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                {
                    if (!TryAddDaysClamped(next, 1, time, out next))
                        return next;
                }
                return next;
            }
            case TodoRecurrence.Weekly:
            {
                int k = 1;
                DateTime next;
                do
                {
                    if (!TryAddDaysClamped(anchor, 7 * k++, time, out next))
                        return next;
                }
                while (next.Date <= baseDay);
                return next;
            }
            case TodoRecurrence.Monthly when monthlyAnchorDay > 0:
                return NextMonthlyByAnchor(anchor, Math.Min(monthlyAnchorDay, 31), time, baseDay);
            case TodoRecurrence.Monthly:
            {
                int k = 1;
                DateTime next;
                do
                {
                    if (!TryAddMonthsClamped(anchor, k++, time, out next))
                        return next;
                }
                while (next.Date <= baseDay);
                return next;
            }
            default:
                return anchor;
        }
    }

    /// <summary>按锚日推算每月重复的下一期：目标月取「锚日与当月天数取小」，一直推到今天之后；到达 9999-12 时安全钳制</summary>
    static DateTime NextMonthlyByAnchor(DateTime anchor, int anchorDay, TimeSpan time, DateTime baseDay)
    {
        var monthStart = anchor.Date.AddDays(1 - anchor.Day);
        for (int k = 1; ; k++)
        {
            int totalMonths = (monthStart.Year - 1) * 12 + (monthStart.Month - 1) + k;
            const int maxTotalMonths = (9999 - 1) * 12 + (12 - 1);
            if (totalMonths > maxTotalMonths)
                return ClampMaxWithTime(time);

            var target = monthStart.AddMonths(k);
            var next = DateTime.SpecifyKind(
                target.AddDays(Math.Min(anchorDay, DateTime.DaysInMonth(target.Year, target.Month)) - 1).Add(time),
                DateTimeKind.Unspecified);
            if (next.Date > baseDay || totalMonths == maxTotalMonths)
                return next;
        }
    }

    /// <summary>
    /// 同步每月重复的锚日：
    /// - 非每月周期或清空截止日期时重置 MonthlyAnchorDay = 0；
    /// - forceFromDue = true（用户在 UI 主动更改了截止日期）或首次记录（MonthlyAnchorDay == 0）时，按当前 DueAt.Day 更新锚日；
    /// - 系统 CreateNextOccurrence 短月推算直接继承原 MonthlyAnchorDay，不走 forceFromDue。
    /// </summary>
    public static void SyncMonthlyAnchorDay(TodoItem item, bool forceFromDue = false)
    {
        if (item.Recurrence != TodoRecurrence.Monthly || item.DueAt is not { } d)
        {
            item.MonthlyAnchorDay = 0;
            return;
        }
        if (forceFromDue || item.MonthlyAnchorDay == 0)
            item.MonthlyAnchorDay = d.Day;
    }

    /// <summary>生成下一期未完成待办（保留文本、详情、优先级、提醒、提前提醒分钟数、锚日与子任务结构）</summary>
    public static TodoItem CreateNextOccurrence(TodoItem completed, DateTime today)
    {
        return new TodoItem
        {
            Id = Guid.NewGuid(),
            Text = completed.Text,
            Details = completed.Details,
            SourceNote = completed.SourceNote,
            AdditionalSources = completed.AdditionalSources?.ToList(),
            ProjectId = completed.ProjectId,
            IsDone = false,
            Priority = completed.Priority,
            DueAt = ComputeNextDue(completed.DueAt, completed.Recurrence, today, completed.MonthlyAnchorDay),
            Remind = completed.Remind,
            RemindAdvanceMinutes = completed.RemindAdvanceMinutes,
            Recurrence = completed.Recurrence,
            RecurrenceSpawned = false,
            MonthlyAnchorDay = completed.MonthlyAnchorDay,
            EstimatedMinutes = completed.EstimatedMinutes,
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
        SourceNote = src.SourceNote,
        AdditionalSources = src.AdditionalSources?.ToList(),
        ProjectId = src.ProjectId,
        IsDone = false,
        Priority = src.Priority,
        EstimatedMinutes = src.EstimatedMinutes,
        DueAt = null,
        Remind = false,
        RemindAdvanceMinutes = 0,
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

    public static DateTime GetReminderTriggerAt(DateTime dueAt, int advanceMinutes)
    {
        if (advanceMinutes <= 0) return dueAt;
        var delta = TimeSpan.FromMinutes(advanceMinutes);
        return dueAt.Ticks > delta.Ticks ? dueAt - delta : DateTime.MinValue;
    }

    public static bool IsReminderDue(TodoItem item, DateTime now) =>
        !item.IsDone &&
        item.Remind &&
        item.DueAt is DateTime due &&
        (item.SnoozedUntil ?? GetReminderTriggerAt(due, item.RemindAdvanceMinutes)) <= now;

    public static string RemindAdvanceLabel(int minutes) => minutes switch
    {
        <= 0 => Loc.Get("Todo.RemindOnTime"),
        5 => Loc.Get("Todo.RemindAdv5m"),
        15 => Loc.Get("Todo.RemindAdv15m"),
        30 => Loc.Get("Todo.RemindAdv30m"),
        60 => Loc.Get("Todo.RemindAdv1h"),
        _ => Loc.F("Todo.RemindAdvCustomFmt", minutes),
    };

    /// <summary>
    /// 计算下一次需要唤醒提醒计时器的时间点（null 表示无需计时：窗口不可见且无待触发提醒）。
    /// windowVisible=true 时同时考虑可见胶囊的逾期切换和跨零点相对日期刷新（即使无任何带 DueAt 的任务也在跨零点唤醒）。
    /// </summary>
    public static DateTime? ComputeNextReminderWake(
        IEnumerable<TodoItem> roots,
        IReadOnlySet<Guid> notified,
        DateTime now,
        bool windowVisible)
    {
        DateTime? nextWake = null;
        bool anyWithDue = false;

        void ScanItem(TodoItem item)
        {
            if (item.DueAt is DateTime due)
            {
                anyWithDue = true;
                if (!item.IsDone)
                {
                    if (item.Remind && !notified.Contains(item.Id))
                    {
                        var triggerAt = item.SnoozedUntil ?? GetReminderTriggerAt(due, item.RemindAdvanceMinutes);
                        if (nextWake == null || triggerAt < nextWake.Value)
                            nextWake = triggerAt;
                    }
                    else if (windowVisible && due >= now)
                    {
                        // IsOverdue 严格判断 d < DateTime.Now，到点后延后 50ms 触发胶囊变红
                        var overdueAt = due <= DateTime.MaxValue.AddMilliseconds(-50) ? due.AddMilliseconds(50) : DateTime.MaxValue;
                        if (nextWake == null || overdueAt < nextWake.Value)
                            nextWake = overdueAt;
                    }
                }
            }
            if (item.Children is { Count: > 0 } children)
            {
                for (int i = 0; i < children.Count; i++)
                    ScanItem(children[i]);
            }
        }

        if (roots is IReadOnlyList<TodoItem> rootList)
        {
            for (int i = 0; i < rootList.Count; i++)
                ScanItem(rootList[i]);
        }
        else
        {
            foreach (var r in roots)
                ScanItem(r);
        }

        if (!windowVisible)
            return anyWithDue ? nextWake : null;

        var midnight = now.Date < DateTime.MaxValue.Date
            ? now.Date.AddDays(1).AddSeconds(1)
            : DateTime.MaxValue;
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
                case "upcoming": quick = TodoQuickFilter.Upcoming; break;
                case "tomorrow": quick = TodoQuickFilter.Tomorrow; break;
                case "unscheduled": quick = TodoQuickFilter.Unscheduled; break;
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
            TodoQuickFilter.Upcoming => "upcoming",
            TodoQuickFilter.Tomorrow => "tomorrow",
            TodoQuickFilter.Unscheduled => "unscheduled",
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

    /// <summary>
    /// 基于 CompletedAt 与截止时间生成「今日日报（weekly=false）/ 本周周报（weekly=true）」结构化 Markdown 复盘稿。
    /// </summary>
    public static string BuildReviewMarkdown(IEnumerable<TodoItem> roots, DateTime now, bool weekly)
    {
        var baseDay = now.Kind == DateTimeKind.Utc ? now.ToLocalTime().Date : now.Date;
        DateTime rangeStart;
        DateTime rangeEnd;
        if (weekly)
        {
            int isoDay = baseDay.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)baseDay.DayOfWeek;
            rangeStart = baseDay.AddDays(1 - isoDay);
            rangeEnd = SafeAddDaysDate(rangeStart, 7);
        }
        else
        {
            rangeStart = baseDay;
            rangeEnd = SafeAddDaysDate(baseDay, 1);
        }

        bool IsCompletedInRange(TodoItem item)
        {
            if (!item.IsDone || item.CompletedAt is not DateTime raw) return false;
            var local = raw.Kind == DateTimeKind.Utc ? raw.ToLocalTime() : raw;
            return local >= rangeStart && (rangeEnd == DateTime.MaxValue.Date ? local.Date <= rangeEnd : local < rangeEnd);
        }

        bool TreeHasCompletedInRange(TodoItem item)
        {
            if (IsCompletedInRange(item)) return true;
            foreach (var c in item.Children)
                if (TreeHasCompletedInRange(c)) return true;
            return false;
        }

        var rootList = roots as IReadOnlyList<TodoItem> ?? roots.ToList();

        var completedRoots = rootList
            .Where(TreeHasCompletedInRange)
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.CompletedAt ?? x.CreatedAt)
            .ToList();

        int completedCount = 0;
        void CountCompletedNodes(TodoItem node)
        {
            if (IsCompletedInRange(node)) completedCount++;
            foreach (var c in node.Children) CountCompletedNodes(c);
        }
        foreach (var r in rootList) CountCompletedNodes(r);

        var upcomingHorizon = SafeAddDaysDate(baseDay, weekly ? 14 : 7);
        IEnumerable<TodoItem> Pending(TodoItem task)
        {
            if (!task.IsDone && (task.DueAt == null || task.DueAt.Value.Date <= upcomingHorizon))
                yield return task;
            else
                foreach (var child in task.Children)
                    foreach (var next in Pending(child)) yield return next;
        }
        var pendingRoots = rootList.SelectMany(Pending)
            .OrderBy(r => r.DueAt ?? DateTime.MaxValue)
            .ThenByDescending(r => r.Priority)
            .ToList();

        var sb = new StringBuilder(512);
        var inv = CultureInfo.InvariantCulture;
        if (weekly)
        {
            var endInclusive = SafeAddDaysDate(rangeStart, 6);
            sb.Append("# ")
              .Append(Loc.F("Todo.ReviewWeeklyTitleFmt",
                  rangeStart.ToString("yyyy-MM-dd", inv),
                  endInclusive.ToString("yyyy-MM-dd", inv)))
              .Append('\n');
        }
        else
        {
            sb.Append("# ")
              .Append(Loc.F("Todo.ReviewDailyTitleFmt", rangeStart.ToString("yyyy-MM-dd", inv)))
              .Append('\n');
        }

        sb.Append("\n> ")
          .Append(Loc.F("Todo.ReviewSummaryFmt", completedCount, pendingRoots.Count))
          .Append("\n\n");

        sb.Append("## ").Append(Loc.Get("Todo.ReviewCompletedHeader")).Append("\n\n");
        if (completedRoots.Count == 0)
        {
            sb.Append("- _").Append(Loc.Get("Todo.ReviewNoneCompleted")).Append("_\n");
        }
        else
        {
            foreach (var r in completedRoots)
                AppendCompletedReviewTree(sb, r, indent: 0, weekly, IsCompletedInRange, TreeHasCompletedInRange);
        }

        sb.Append("\n## ").Append(Loc.Get("Todo.ReviewPendingHeader")).Append("\n\n");
        if (pendingRoots.Count == 0)
        {
            sb.Append("- _").Append(Loc.Get("Todo.ReviewNonePending")).Append("_\n");
        }
        else
        {
            foreach (var p in pendingRoots)
                AppendPendingReviewTree(sb, p, indent: 0);
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    static void AppendCompletedReviewTree(
        StringBuilder sb,
        TodoItem item,
        int indent,
        bool weekly,
        Func<TodoItem, bool> isCompletedInRange,
        Func<TodoItem, bool> treeHasCompletedInRange)
    {
        bool selfInRange = isCompletedInRange(item);
        if (!selfInRange && !treeHasCompletedInRange(item))
            return;

        if (indent > 0) sb.Append(' ', indent * 2);
        sb.Append(item.IsDone ? "- [x] " : "- [ ] ");
        AppendPriorityPrefix(sb, item.Priority);
        sb.Append(SanitizeInlineMarkdown(item.Text));

        if (selfInRange && item.CompletedAt is DateTime ca)
        {
            var local = ca.Kind == DateTimeKind.Utc ? ca.ToLocalTime() : ca;
            var fmt = weekly ? "MM-dd HH:mm" : "HH:mm";
            sb.Append(" (").Append(local.ToString(fmt, CultureInfo.InvariantCulture)).Append(')');
        }
        sb.Append('\n');

        foreach (var c in item.Children)
        {
            if (selfInRange)
            {
                // 父任务在周期内完成时，一并附上其子任务明细
                AppendSubtaskAll(sb, c, indent + 1, weekly, isCompletedInRange);
            }
            else if (treeHasCompletedInRange(c))
            {
                AppendCompletedReviewTree(sb, c, indent + 1, weekly, isCompletedInRange, treeHasCompletedInRange);
            }
        }
    }

    static void AppendSubtaskAll(StringBuilder sb, TodoItem item, int indent, bool weekly, Func<TodoItem, bool> isCompletedInRange)
    {
        sb.Append(' ', indent * 2);
        sb.Append(item.IsDone ? "- [x] " : "- [ ] ");
        AppendPriorityPrefix(sb, item.Priority);
        sb.Append(SanitizeInlineMarkdown(item.Text));
        if (isCompletedInRange(item) && item.CompletedAt is DateTime ca)
        {
            var local = ca.Kind == DateTimeKind.Utc ? ca.ToLocalTime() : ca;
            var fmt = weekly ? "MM-dd HH:mm" : "HH:mm";
            sb.Append(" (").Append(local.ToString(fmt, CultureInfo.InvariantCulture)).Append(')');
        }
        sb.Append('\n');
        foreach (var c in item.Children)
            AppendSubtaskAll(sb, c, indent + 1, weekly, isCompletedInRange);
    }

    static void AppendPendingReviewTree(StringBuilder sb, TodoItem item, int indent)
    {
        if (item.IsDone)
        {
            foreach (var child in item.Children) AppendPendingReviewTree(sb, child, indent);
            return;
        }
        if (indent > 0) sb.Append(' ', indent * 2);
        sb.Append("- [ ] ");
        AppendPriorityPrefix(sb, item.Priority);
        sb.Append(SanitizeInlineMarkdown(item.Text));
        if (item.DueAt is DateTime due)
            sb.Append(" (").Append(due.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(')');
        sb.Append('\n');

        foreach (var c in item.Children)
            AppendPendingReviewTree(sb, c, indent + 1);
    }

    static void AppendPriorityPrefix(StringBuilder sb, int priority)
    {
        if (priority <= 0) return;
        sb.Append('[').Append(Loc.PriorityName(priority)).Append("] ");
    }

    static string SanitizeInlineMarkdown(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : text.Replace("\r", "").Replace('\n', ' ').Trim();
}
