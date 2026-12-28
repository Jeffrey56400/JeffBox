using TodoApp.Models;

namespace TodoApp.Services;

internal readonly record struct TimeBlock(DateTime Start, int Minutes)
{
    public bool Valid => Minutes is > 0 and <= 480 &&
        Start.Ticks <= DateTime.MaxValue.Ticks - TimeSpan.FromMinutes(Minutes).Ticks;
    public DateTime End => Start.AddMinutes(Minutes);
    public bool Overlaps(TimeBlock other) => Start < other.End && End > other.Start;
}

internal sealed class TimePlanner
{
    readonly List<(TimeBlock Block, TodoItem Task)> _reserved = [];

    internal WorkHours Hours { get; set; }
    internal TimePlanner(IEnumerable<TodoItem> items, Guid self, WorkHours? hours = null)
    {
        Hours = hours is { Valid: true } ? hours : new();
        foreach (var item in items)
        {
            if (item.IsDone || item.Id == self || item.PlanAt is not DateTime at) continue;
            _reserved.Add((new(at, item.EstimatedMinutes), item));
        }
        _reserved.Sort((a, b) => a.Block.Start.CompareTo(b.Block.Start));
    }

    internal TodoItem? Conflict(TimeBlock candidate)
    {
        if (!candidate.Valid) throw new ArgumentOutOfRangeException(nameof(candidate));
        foreach (var row in _reserved)
        {
            if (row.Block.Start >= candidate.End) break;
            if (row.Block.Overlaps(candidate)) return row.Task;
        }
        return null;
    }

    internal TimeBlock? Suggest(DateTime from, int minutes)
    {
        if (minutes is < 1 or > 480) return null;
        var date = from.Date;
        long gap = TimeSpan.FromMinutes(Hours.Buffer).Ticks;
        long duration = TimeSpan.FromMinutes(minutes).Ticks;
        for (int day = 0; day < 14; day++)
        {
            foreach (var (open, close) in Hours.Slots(date))
            {
                var ticks = Math.Max(open.Ticks, from.Ticks);
                foreach (var row in _reserved)
                {
                    if (row.Block.End.Ticks + gap <= ticks) continue;
                    if (row.Block.Start.Ticks - gap >= ticks + duration) break;
                    ticks = row.Block.End.Ticks + gap;
                    if (ticks >= close.Ticks) break;
                }
                if (close.Ticks - ticks >= duration) return new(new DateTime(ticks, from.Kind), minutes);
            }
            if (date == DateTime.MaxValue.Date) break;
            date = date.AddDays(1);
        }
        return null;
    }
}
