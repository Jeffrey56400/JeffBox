using TodoApp.Services;
using TodoApp.Models;

namespace JeffBox.Tests;

public sealed class RefineSchedulerTests
{
    static readonly DateTime At = new(2027, 1, 4, 9, 0, 0);

    [Fact]
    public void SmallSchedulesMatchAnIndependentMinuteGrid()
    {
        var random = new Random(981);
        int solved = 0;
        for (int round = 0; round < 120; round++)
        {
            var hours = new WorkHours { Open = 540, Close = 660, Split = true, Pause = 590, Resume = 600, Buffer = round % 2 * 5 };
            var items = Enumerable.Range(0, random.Next(2, 6)).Select(i => new TodoItem
            {
                Text = "T" + i,
                DueAt = At.AddMinutes(random.Next(6, 25) * 5),
                EstimatedMinutes = random.Next(2, 10) * 5
            }).ToArray();
            // Enumerate start times in original item order. All limits are multiples of five minutes.
            var cache = new HashSet<(int, uint)>();
            bool Possible(int index, uint occupied)
            {
                if (index == items.Length) return true;
                if (!cache.Add((index, occupied))) return false;
                var task = items[index]; int span = task.EstimatedMinutes / 5;
                int limit = (int)(task.DueAt!.Value - At).TotalMinutes / 5;
                for (int begin = 0; begin + span <= limit; begin++)
                {
                    if (begin < 12 && begin + span > 10) continue;
                    uint mask = ((1u << span) - 1) << begin;
                    if ((occupied & mask) != 0) continue;
                    if (hours.Buffer > 0) mask |= (mask >> 1) | (mask << 1);
                    if (Possible(index + 1, occupied | mask)) return true;
                }
                return false;
            }
            var draft = WeekProposal.Create(items, items.Select(t => t.Id), hours, At);
            Assert.Equal(Possible(0, 0), draft.Feasible);
            Assert.All(items, t => Assert.Null(t.PlannedStart));
            if (!draft.Feasible) continue;
            solved++;
            var plans = draft.Rows.OrderBy(t => t.Start).ToArray();
            Assert.Equal(items.Length, plans.Select(p => p.Id).Distinct().Count());
            for (int i = 0; i < plans.Length; i++)
            {
                var begin = plans[i].Start!.Value;
                var end = begin.AddMinutes(plans[i].Duration);
                Assert.True(begin >= At && end <= plans[i].Due);
                Assert.True(end <= At.AddMinutes(50) || begin >= At.AddMinutes(60));
                if (i > 0) Assert.True(plans[i - 1].Start!.Value.AddMinutes(plans[i - 1].Duration + hours.Buffer) <= begin);
            }
        }
        Assert.InRange(solved, 5, 115);
    }

    [Fact]
    public void LargeIncompleteBatchIsBoundedAndDoesNotWriteAnything()
    {
        var items = Enumerable.Range(0, 250).Select(i => new TodoItem { Text = "T" + i, DueAt = At.AddMinutes(120), EstimatedMinutes = 25 }).ToArray();
        var plan = WeekProposal.Create(items, items.Select(t => t.Id), new(), At);
        Assert.False(plan.Feasible);
        Assert.True(plan.SearchLimited);
        Assert.All(items, i => Assert.Null(i.PlannedStart));
    }

    [Fact]
    public void ReorderedPlansCanBeCommittedAndUndoneAsOneGroup()
    {
        using var sb = new SandboxScope();
        var small = new TodoItem { Text = "short", DueAt = At.AddMinutes(115), EstimatedMinutes = 25 };
        var large = new TodoItem { Text = "long", DueAt = At.AddMinutes(120), EstimatedMinutes = 60 };
        TodoStorage.Save([small, large]);
        TestWindow.With((host, _) =>
        {
            var hours = new WorkHours { Open = 540, Close = 660, Split = true, Pause = 600, Resume = 630 };
            host.ToolSettings.PlanningHours = hours;
            var result = WeekProposal.Create(host.PlanningRows(), [small.Id, large.Id], hours, At);
            Assert.True(result.Adjusted);
            var update = host.CommitWeek(result, At);
            Assert.NotNull(update.Undo);
            Assert.Equal(At, host.PlanningRows().Single(r => r.Id == large.Id).PlanAt);
            Assert.True(update.Undo!());
            Assert.All(host.PlanningRows(), t => Assert.Null(t.PlanAt));
        });
    }
}
