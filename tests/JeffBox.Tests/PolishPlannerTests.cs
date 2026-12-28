using TodoApp.Services;
using TodoApp.Models;

namespace JeffBox.Tests;

public sealed class PolishPlannerTests
{
    static readonly DateTime Morning = new(2027, 1, 4, 9, 0, 0);
    [Fact]
    public void AgendaHighlightsOnlyWholeMinutesAfterNowAndOutsideBuffers()
    {
        var hours = new WorkHours { Buffer = 5, Close = 630 };
        var day = CapacityPlanner.Measure(Morning.Date, Morning, hours,
            [new AgendaSlot(Morning.AddMinutes(30), Morning.AddMinutes(60))]);
        Assert.Equal(new AgendaSlot(Morning.AddMinutes(1), Morning.AddMinutes(25)), day.NextOpening(Morning.AddSeconds(1)));
        Assert.Equal(new AgendaSlot(Morning.AddMinutes(65), Morning.AddMinutes(90)), day.NextOpening(Morning.AddMinutes(24.5)));
        Assert.Null(day.NextOpening(Morning.AddMinutes(90)));
        Assert.Null(day.NextOpening(Morning.AddDays(1)));
    }
    [Fact]
    public void CombinedPreviewReservesIndependentGapsAndDoesNotTouchItsInputs()
    {
        var call = new TodoItem { Text = "Call", PlannedStart = Morning.AddMinutes(45), EstimatedMinutes = 20 };
        var urgent = new TodoItem { Text = "Review", DueAt = Morning.AddMinutes(35), EstimatedMinutes = 30 };
        var later = new TodoItem { Text = "Follow up", EstimatedMinutes = 15 };
        var hours = new WorkHours { Buffer = 5 };
        var result = WeekProposal.Create([call, later, urgent], [later.Id, urgent.Id], hours, Morning);
        Assert.True(result.Feasible);
        Assert.Equal(urgent.Id, result.Rows[0].Id);
        Assert.Equal(Morning, result.Rows[0].Start);
        Assert.Equal(Morning.AddMinutes(70), result.Rows[1].Start);
        Assert.Null(urgent.PlannedStart);
        Assert.Null(later.PlannedStart);
        Assert.Equal(Morning.AddMinutes(35), urgent.DueAt);
    }

    [Fact]
    public void LateOrMissingEstimatesPreventTheEntireBatch()
    {
        var one = new TodoItem { Text = "First", DueAt = Morning.AddMinutes(25), EstimatedMinutes = 20 };
        var two = new TodoItem { Text = "Second", DueAt = Morning.AddMinutes(30), EstimatedMinutes = 20 };
        var busy = WeekProposal.Create([one, two], [one.Id, two.Id], new(), Morning);
        Assert.False(busy.Feasible);
        Assert.True(busy.Rows[1].Risk);
        two.EstimatedMinutes = 0;
        Assert.False(WeekProposal.Create([one, two], [one.Id, two.Id], new(), Morning).Feasible);
        Assert.Empty(WeekProposal.Create([one], [one.Id, two.Id], new(), Morning).Rows);
    }

    [Fact]
    public void GapsCrossingTheRestPeriodKeepRequiredBuffers()
    {
        var a = new TodoItem { Text = "Long", EstimatedMinutes = 30, DueAt = Morning.AddHours(3) };
        var b = new TodoItem { Text = "Short", EstimatedMinutes = 10 };
        var hours = new WorkHours { Open = 540, Split = true, Pause = 560, Resume = 565, Close = 720, Buffer = 18 };
        var plan = WeekProposal.Create([a, b], [a.Id, b.Id], hours, Morning);
        Assert.True(plan.Feasible);
        Assert.Equal(Morning.AddMinutes(25), plan.Rows[0].Start);
        Assert.Equal(Morning.AddMinutes(73), plan.Rows[1].Start);
    }

    [Fact]
    public void CombinedSchedulingAndUndoBothRefuseStaleChanges()
    {
        using var sb = new SandboxScope();
        var one = new TodoItem { Text = "First", EstimatedMinutes = 30, DueAt = Morning.AddHours(1) };
        var two = new TodoItem { Text = "Second", EstimatedMinutes = 20 };
        TodoStorage.Save([one, two]);
        TestWindow.With((host, tasks) =>
        {
            var hours = host.ToolSettings.PlanningHours;
            var draft = WeekProposal.Create(host.PlanningRows(), [one.Id, two.Id], hours, Morning);
            Assert.True(draft.Feasible);
            Assert.Null(host.CommitWeek(draft, Morning.AddMinutes(3)).Undo);
            Assert.All(tasks, t => Assert.Null(t.Item.PlannedStart));
            var change = host.CommitWeek(draft, Morning);
            Assert.NotNull(change.Undo);
            Assert.All(tasks, t => Assert.NotNull(t.Item.PlannedStart));
            Assert.True(change.Undo!());
            Assert.All(tasks, t => Assert.Null(t.Item.PlannedStart));
            var next = host.CommitWeek(draft, Morning);
            Assert.NotNull(next.Undo);
            tasks[1].Item.EstimatedMinutes++;
            Assert.False(next.Undo!());
            Assert.All(tasks, t => Assert.NotNull(t.Item.PlannedStart));
        });
    }
}
