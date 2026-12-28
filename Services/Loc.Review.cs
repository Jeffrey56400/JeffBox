namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> ReviewStrings() =>
        new Dictionary<string, (string Zh, string En)>
        {
            ["Hours.Title"] = ("工作时段与专注周报", "Work hours and focus review"),
            ["Hours.Set"] = ("工作时段", "Work hours"),
            ["Hours.Week"] = ("工作日", "Mon–Fri"),
            ["Hours.Every"] = ("每天", "Every day"),
            ["Hours.Revert"] = ("恢复默认", "Defaults"),
            ["Hours.From"] = ("开始", "Start"),
            ["Hours.To"] = ("结束", "End"),
            ["Hours.Split"] = ("预留休息时间", "Reserve a break"),
            ["Hours.Pause"] = ("休息开始", "Break from"),
            ["Hours.Resume"] = ("休息结束", "Break until"),
            ["Hours.Buffer"] = ("任务间隔（分钟）", "Buffer (min)"),
            ["Hours.Gap"] = ("间隔 {0} 分钟", "{0} min buffer"),
            ["Hours.Bad"] = ("至少选择一天。时间须由早到晚，间隔为 0–120 分钟。", "Select at least one day. Enter times in order and a buffer of 0–120 minutes."),
            ["Hours.Scope"] = ("仅用于未来 14 天的空档推荐，手动安排不受限制。", "Applies to suggested openings over the next 14 days. Manual plans are unrestricted."),
            ["Hours.Hint"] = ("未来 14 天 · {0}", "Next 14 days · {0}"),
            ["Week.Title"] = ("专注周报", "Focus this week"),
            ["Week.Opt"] = ("记录我主动开始的专注时段", "Log my manual focus sessions"),
            ["Week.Hint"] = ("仅本地记录。暂停不计时，停止或暂停后更新。关闭后保留已有记录。", "Local only. Totals update on pause or stop and exclude pauses. Turning this off preserves past entries."),
            ["Week.Clear"] = ("清空本周记录", "Clear shown week"),
            ["Week.Confirm"] = ("确认清空专注记录？计划和待办会保留。", "Clear focus entries for this week? Plans and tasks will be kept."),
            ["Week.Erase"] = ("确认清空", "Confirm clear"),
            ["Week.Cleared"] = ("该周专注记录已清空", "Focus entries cleared"),
            ["Week.Last"] = ("上一周", "Previous week"),
            ["Week.Next"] = ("下一周", "Next week"),
            ["Week.Now"] = ("本周", "This week"),
            ["Week.Plan"] = ("计划", "Planned"),
            ["Week.Focus"] = ("已专注", "Focused"),
            ["Week.Group"] = ("工作区", "Workspace"),
            ["Week.General"] = ("未分组", "Unassigned"),
            ["Week.Past"] = ("原工作区", "Former workspace"),
            ["Week.Total"] = ("合计", "Total"),
            ["Week.Error"] = ("无法读取专注记录，原文件已保留。", "Unable to read focus entries. Original file preserved."),
            ["Week.Explain"] = ("计划按本周内的时段统计。关联多个工作区时，优先当前项目，其次置顶项目。", "Plans count only the portion inside this week. The current project wins ties, then the pinned one."),
            ["Week.Failed"] = ("专注记录保存失败", "Focus entry could not be saved"),
            ["Week.Min"] = ("{0} 分钟", "{0} min"),
            ["Week.Sec"] = ("{0} 秒", "{0} sec"),
        };
}
