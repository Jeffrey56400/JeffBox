using System.Globalization;
using System.Text.RegularExpressions;
using TodoApp.Models;

namespace TodoApp;

public sealed record TodoQuickParseResult(
    string Title,
    DateTime? DueAt,
    bool HasExplicitTime,
    bool ReminderEnabled,
    int? Priority,
    TodoRecurrence? Recurrence);

/// <summary>
/// 快速输入框的内联自然语言令牌解析器（无任何 WPF UI 依赖，100% 纯函数可单测）。
/// 仅在空白/词边界处识别显式日期（今天/明天/后天/下周一..日 + 可选 HH:mm）、优先级（!高/!中/!低/!p3..p1）与重复词（每天/每个工作日/每周/每月），
/// 且仅当剥离已识别令牌后仍剩余非空标题文本时才执行剥离与属性提取。
/// </summary>
public static partial class TodoQuickParse
{
    [GeneratedRegex(@"^(?<h>[01]?\d|2[0-3])[:：](?<m>[0-5]\d)$")]
    private static partial Regex TimeOnlyRegex();

    [GeneratedRegex(@"^(?<date>今天|今日|明天|明日|后天|下(?:周|星期)[一二三四五六日天]|(?:本周|周|星期)[一二三四五六日天]|today|tomorrow|tmr)(?<time>(?:[01]?\d|2[0-3])[:：][0-5]\d)?$", RegexOptions.IgnoreCase)]
    private static partial Regex RelativeDateTokenRegex();

    public static TodoQuickParseResult Parse(string? raw, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new TodoQuickParseResult("", null, false, false, null, null);

        var trimmed = raw.Trim();
        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return new TodoQuickParseResult("", null, false, false, null, null);

        var baseToday = DateTime.SpecifyKind(
            now.Kind == DateTimeKind.Utc ? now.ToLocalTime().Date : now.Date,
            DateTimeKind.Unspecified);

        var kept = new List<string>(tokens.Length);
        DateTime? dueAt = null;
        bool hasExplicitTime = false;
        int? priority = null;
        TodoRecurrence? recurrence = null;

        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];

            if (priority == null && TryParsePriorityToken(tok, out var pri))
            {
                priority = pri;
                continue;
            }

            if (recurrence == null && TryParseRecurrenceToken(tok, out var rec))
            {
                recurrence = rec;
                continue;
            }

            if (dueAt == null && TryParseDateToken(tok, baseToday, out var parsedDate, out var inlineTime))
            {
                if (inlineTime is TimeSpan tsInline)
                {
                    dueAt = DateTime.SpecifyKind(parsedDate.Add(tsInline), DateTimeKind.Unspecified);
                    hasExplicitTime = true;
                }
                else if (i + 1 < tokens.Length && TryParseClockTime(tokens[i + 1], out var tsNext))
                {
                    dueAt = DateTime.SpecifyKind(parsedDate.Add(tsNext), DateTimeKind.Unspecified);
                    hasExplicitTime = true;
                    i++; // 消费紧随其后的 HH:mm 令牌
                }
                else
                {
                    dueAt = DateTime.SpecifyKind(parsedDate.AddHours(9), DateTimeKind.Unspecified);
                    hasExplicitTime = false;
                }
                continue;
            }

            kept.Add(tok);
        }

        // 若剥离后无任何有效标题剩余（如用户仅输入了「每天」或「明天 15:00」），保留完整字面量标题不做提取
        if (kept.Count == 0)
            return new TodoQuickParseResult(trimmed, null, false, false, null, null);

        var cleanTitle = string.Join(" ", kept);
        return new TodoQuickParseResult(
            Title: cleanTitle,
            DueAt: dueAt,
            HasExplicitTime: hasExplicitTime,
            ReminderEnabled: dueAt != null,
            Priority: priority,
            Recurrence: recurrence);
    }

    internal static bool TryParsePriorityToken(string token, out int priority)
    {
        switch (token.ToLowerInvariant())
        {
            case "!高":
            case "!p3":
            case "!3":
            case "!high":
                priority = 3;
                return true;
            case "!中":
            case "!p2":
            case "!2":
            case "!mid":
            case "!med":
                priority = 2;
                return true;
            case "!低":
            case "!p1":
            case "!1":
            case "!low":
                priority = 1;
                return true;
            case "!无":
            case "!p0":
            case "!0":
            case "!none":
                priority = 0;
                return true;
            default:
                priority = 0;
                return false;
        }
    }

    internal static bool TryParseRecurrenceToken(string token, out TodoRecurrence recurrence)
    {
        switch (token.ToLowerInvariant())
        {
            case "每天":
            case "每日":
            case "daily":
                recurrence = TodoRecurrence.Daily;
                return true;
            case "每个工作日":
            case "每工作日":
            case "工作日":
            case "workdays":
            case "weekdays":
                recurrence = TodoRecurrence.Workdays;
                return true;
            case "每周":
            case "weekly":
                recurrence = TodoRecurrence.Weekly;
                return true;
            case "每月":
            case "monthly":
                recurrence = TodoRecurrence.Monthly;
                return true;
            default:
                recurrence = TodoRecurrence.None;
                return false;
        }
    }

    internal static bool TryParseClockTime(string token, out TimeSpan time)
    {
        var m = TimeOnlyRegex().Match(token);
        if (m.Success &&
            int.TryParse(m.Groups["h"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int h) &&
            int.TryParse(m.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int min))
        {
            time = new TimeSpan(h, min, 0);
            return true;
        }
        time = default;
        return false;
    }

    static bool TryParseDateToken(string token, DateTime baseToday, out DateTime date, out TimeSpan? inlineTime)
    {
        date = default;
        inlineTime = null;

        var m = RelativeDateTokenRegex().Match(token);
        if (!m.Success) return false;

        var dateWord = m.Groups["date"].Value.ToLowerInvariant();
        if (m.Groups["time"].Success && TryParseClockTime(m.Groups["time"].Value, out var ts))
            inlineTime = ts;

        int curIso = baseToday.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)baseToday.DayOfWeek;

        int offsetDays;
        switch (dateWord)
        {
            case "今天":
            case "今日":
            case "today":
                offsetDays = 0;
                break;
            case "明天":
            case "明日":
            case "tomorrow":
            case "tmr":
                offsetDays = 1;
                break;
            case "后天":
                offsetDays = 2;
                break;
            default:
                if (dateWord.StartsWith("下周", StringComparison.Ordinal) ||
                    dateWord.StartsWith("下星期", StringComparison.Ordinal))
                {
                    int targetIso = ParseChineseWeekday(dateWord[^1]);
                    if (targetIso <= 0) return false;
                    offsetDays = 7 - curIso + targetIso;
                }
                else
                {
                    int targetIso = ParseChineseWeekday(dateWord[^1]);
                    if (targetIso <= 0) return false;
                    offsetDays = targetIso >= curIso ? targetIso - curIso : 7 - curIso + targetIso;
                }
                break;
        }

        var maxDays = (DateTime.MaxValue.Date - baseToday).Days;
        date = baseToday.AddDays(Math.Min(offsetDays, maxDays));
        return true;
    }

    static int ParseChineseWeekday(char ch) => ch switch
    {
        '一' => 1,
        '二' => 2,
        '三' => 3,
        '四' => 4,
        '五' => 5,
        '六' => 6,
        '日' or '天' => 7,
        _ => 0,
    };
}
