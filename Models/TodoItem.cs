using System.Text.Json.Serialization;

namespace TodoApp.Models;

/// <summary>旧版扁平子任务（v2.0 及以前的数据格式，加载时自动迁移为 Children，仅保留用于反序列化）</summary>
public class SubTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public bool IsDone { get; set; }
}

/// <summary>待办重复周期（0=不重复，向后兼容缺省 JSON 字段）</summary>
public enum TodoRecurrence
{
    None = 0,
    Daily = 1,
    Workdays = 2,
    Weekly = 3,
    Monthly = 4,
}

/// <summary>
/// 一条待办事项（树形结构，子任务即完整的 TodoItem，可无限嵌套）。
/// Priority: 0=无 1=低 2=中 3=高；Details 支持 Markdown-lite 与 ![图片](附件名) 引用。
/// </summary>
public class TodoItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public string Details { get; set; } = "";
    public bool IsDone { get; set; }
    public int Priority { get; set; }
    public DateTime? DueAt { get; set; }
    public bool Remind { get; set; }
    public List<TodoItem> Children { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    /// <summary>重复周期；默认 None，不写入旧版 JSON</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TodoRecurrence Recurrence { get; set; }

    /// <summary>是否已为本次完成生成下一期。取消完成时清除，并删掉对应的下一期。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecurrenceSpawned { get; set; }

    /// <summary>本次完成自动生成的下一期待办 Id。取消完成时用来撤回那一条。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid? SpawnedNextId { get; set; }

    /// <summary>
    /// 每月重复的锚日（1-31，0=未记录，旧数据自然兼容并沿用按上一期截止日推算的行为）。
    /// 下一期按「锚日与当月天数取小」计算，短月钳制到月末后仍能回到锚日（31 日 → 2 月 28 日 → 3 月 31 日）。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MonthlyAnchorDay { get; set; }

    /// <summary>子任务是否处于收起状态（默认 false=展开，向后兼容缺省 JSON 字段）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsCollapsed { get; set; }

    /// <summary>旧版数据，加载迁移后置 null（序列化时忽略）</summary>
    public List<SubTask>? SubTasks { get; set; }
}
