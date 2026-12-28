namespace TodoApp.Services;

public sealed record WorkHours
{
    public int Days { get; init; } = 127;
    public int Open { get; init; } = 540;
    public int Close { get; init; } = 1080;
    public bool Split { get; init; }
    public int Pause { get; init; } = 720;
    public int Resume { get; init; } = 780;
    public int Buffer { get; init; }

    internal static WorkHours Weekdays => new() { Days = 31, Split = true, Buffer = 5 };
    internal static int Index(DateTime day) => ((int)day.DayOfWeek + 6) % 7;
    internal bool Valid => Days is > 0 and <= 127 && Open >= 0 && Open < Close && Close <= 1440 &&
        (!Split || Open < Pause && Pause < Resume && Resume < Close) && Buffer is >= 0 and <= 120;

    internal IEnumerable<(DateTime Start, DateTime End)> Slots(DateTime day)
    {
        if ((Days & 1 << Index(day)) == 0) yield break;
        DateTime At(int minute) => minute == 1440 && day.Date == DateTime.MaxValue.Date
            ? DateTime.MaxValue : day.Date.AddMinutes(minute);
        yield return (At(Open), At(Split ? Pause : Close));
        if (Split) yield return (At(Resume), At(Close));
    }

    internal static string Time(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";
    internal static string Name(int i) => Loc.Lang == "en" ? new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" }[i]
        : "周" + "一二三四五六日"[i];
    internal string Description()
    {
        string days = Days switch
        {
            127 => Loc.Get("Hours.Every"),
            31 => Loc.Get("Hours.Week"),
            _ => string.Join(" ", Enumerable.Range(0, 7).Where(i => (Days & 1 << i) != 0).Select(Name))
        };
        var ranges = Time(Open) + "–" + (Split ? Time(Pause) + " / " + Time(Resume) + "–" : "") + Time(Close);
        return days + " · " + ranges + (Buffer > 0 ? " · " + Loc.F("Hours.Gap", Buffer) : "");
    }
}
