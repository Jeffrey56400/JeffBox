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
    DateTime? _dueAt;
    string? _cachedPinyinSource;
    string? _cachedPinyinInitials;
    string? _cachedWordInitials;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public string Details { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NoteLink? SourceNote { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<NoteLink>? AdditionalSources { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? InboxKeys { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LifeLink { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LifeAnchor { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LifeScheduled { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LifeTitle { get; set; }

    internal IEnumerable<NoteLink> Sources()
    {
        if (SourceNote != null) yield return SourceNote;
        if (AdditionalSources == null) yield break;
        foreach (var link in AdditionalSources)
            if (link != null && !string.IsNullOrWhiteSpace(link.FilePath)) yield return link;
    }

    public bool IsDone { get; set; }
    public int Priority { get; set; }

    /// <summary>
    /// 截止时间：统一按本地钟面时间（DateTimeKind.Unspecified）存储与比较；
    /// 反序列化或外部传入 Utc 时先换算为本地时间再剥离 Kind，避免跨时区分裂与序列化混带偏移。
    /// </summary>
    public DateTime? DueAt
    {
        get => _dueAt;
        set => _dueAt = NormalizeWallClock(value);
    }

    public bool Remind { get; set; }

    int _estimate;
    DateTime? _planned;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EstimatedMinutes
    {
        get => _estimate;
        set => _estimate = Math.Clamp(value, 0, 480);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? PlannedStart
    {
        get => _planned;
        set => _planned = NormalizeWallClock(value);
    }

    [JsonIgnore]
    public DateTime? PlanAt => EstimatedMinutes > 0 && PlannedStart is DateTime start &&
        start.Ticks <= DateTime.MaxValue.Ticks - TimeSpan.FromMinutes(EstimatedMinutes).Ticks ? start : null;

    DateTime? _snoozedUntil;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? SnoozedUntil
    {
        get => _snoozedUntil;
        set => _snoozedUntil = NormalizeWallClock(value);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextOccurrenceBaseline { get; set; }

    /// <summary>提前提醒分钟数（0=准点，支持 5 / 15 / 30 / 60 等；默认 0 不写入旧版 JSON）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RemindAdvanceMinutes { get; set; }

    public List<TodoItem> Children { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    public static DateTime NormalizeWallClock(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc
            ? DateTime.SpecifyKind(dt.ToLocalTime(), DateTimeKind.Unspecified)
            : DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);

    public static DateTime? NormalizeWallClock(DateTime? dt) =>
        dt is DateTime v ? NormalizeWallClock(v) : null;

    internal (string PinyinInitials, string WordInitials, bool HasCjk) GetCachedSearchInitials()
    {
        var src = Text ?? "";
        if (!ReferenceEquals(_cachedPinyinSource, src) && _cachedPinyinSource != src)
        {
            _cachedPinyinSource = src;
            _cachedPinyinInitials = TodoApp.Services.Pinyin.GetInitials(src);
            _cachedWordInitials = BuildAsciiWordInitials(src);
        }
        bool hasCjk = false;
        foreach (var ch in src)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
            {
                hasCjk = true;
                break;
            }
        }
        return (_cachedPinyinInitials ?? "", _cachedWordInitials ?? "", hasCjk);
    }

    static string BuildAsciiWordInitials(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(8);
        bool prevAlnum = false;
        char prev = '\0';
        foreach (var c in text)
        {
            bool alnum = char.IsAsciiLetterOrDigit(c);
            if (alnum)
            {
                bool camel = prevAlnum && char.IsAsciiLetterLower(prev) && char.IsAsciiLetterUpper(c);
                if (!prevAlnum || camel)
                    sb.Append(char.ToLowerInvariant(c));
            }
            prevAlnum = alnum;
            prev = c;
        }
        return sb.ToString();
    }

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
