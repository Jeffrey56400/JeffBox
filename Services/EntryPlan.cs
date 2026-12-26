namespace TodoApp.Services;

internal enum EntryChoice { Auto, Silent, Remind, Literal }

internal static class EntryPlan
{
    internal static string SelectionTitle(string line)
    {
        var title = line.Trim();
        foreach (var marker in new[] { "- [ ] ", "- [x] ", "* [ ] ", "* [x] ", "- ", "* " })
            if (title.StartsWith(marker, StringComparison.OrdinalIgnoreCase)) return title[marker.Length..].Trim();
        return title;
    }

    internal static bool WantsReminder(EntryChoice choice, bool fallback) => choice switch
    {
        EntryChoice.Silent or EntryChoice.Literal => false,
        EntryChoice.Remind => true,
        _ => fallback
    };

    internal static TodoQuickParseResult Parse(string text, DateTime now, DateTime day, EntryChoice choice)
    {
        if (choice == EntryChoice.Literal)
            return new TodoQuickParseResult(text.Trim(), null, false, false, null, null);
        var parsed = TimelineDay.Parse(text, now, day);
        return parsed with { ReminderEnabled = parsed.DueAt.HasValue && WantsReminder(choice, parsed.ReminderEnabled) };
    }
}
