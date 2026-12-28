namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> ScheduleStrings() =>
        new Dictionary<string, (string Zh, string En)>
        {
            ["Time.FromYesterday"] = ("接上日", "Continued"),
            ["Time.ToTomorrow"] = ("至次日", "Continues"),
            ["Time.Piece"] = ("{0} · 本日 {1} 分钟，共 {2} 分钟", "{0} · {1} min today, {2} min total"),
            ["Time.Plan"] = ("计划 {0}", "Plan {0}"),
            ["Time.Same"] = ("已在目标日期", "Already on that date"),
            ["Time.Both"] = ("一起顺延", "Move both"),
            ["Time.PlanTomorrow"] = ("计划移到明天", "Plan tomorrow"),
            ["Time.DueTomorrow"] = ("明天截止", "Due tomorrow"),
            ["Time.Deadline"] = ("调整截止", "Edit deadline"),
            ["Time.SetDue"] = ("设置截止", "Set deadline"),
            ["Time.NewPlan"] = ("安排时段", "Plan time"),
            ["Time.EditPlan"] = ("调整计划", "Edit plan"),
            ["Time.SavedBoth"] = ("计划与截止已一起调整", "Moved plan and deadline"),
            ["Time.PreviewBoth"] = ("选择新的计划日期，截止时间将等量移动", "Choose a plan date. The deadline moves by the same amount."),
            ["Time.DueOnly"] = ("仅截止", "Deadlines"),
            ["Time.All"] = ("计划与截止", "Plans + deadlines"),
            ["Time.Clean"] = ("简洁月历", "Light grid"),
            ["Time.DueNone"] = ("这天没有截止事项", "Nothing due on this day"),
            ["Time.Options"] = ("月历显示选项", "Calendar options"),
            ["Time.Extra"] = ("另有 {0} 项", "+{0} more"),
            ["Time.AskLate"] = ("仍然调整", "Move anyway"),
            ["Time.Done"] = ("时间已更新", "Schedule updated"),
        };
}
