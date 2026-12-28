namespace TodoApp.Services;

// Navigation stores an opaque document key and positions, never the note content.
public sealed record ProjectPlace(string Id, string? DocumentKey, int Line, bool InNote, Guid? Task, string? Revision = null)
{
    internal static string? Key(LaunchWorkspace plan) => plan.Note is { } note
        ? LaunchHistory.NoteKey(note.FilePath + "|" + note.Line + "|" + note.Quote) : null;

    internal static ProjectPlace? Find(AppSettings settings, LaunchWorkspace plan)
    {
        if (!settings.RecentLaunchesEnabled) return null;
        var mark = settings.ProjectPlaces.FirstOrDefault(m => m.Id == plan.Id);
        return mark?.DocumentKey == Key(plan) ? mark : null;
    }

    internal static void Remember(AppSettings settings, LaunchWorkspace plan, bool inNote, int line, Guid? taskId, string? revision = null)
    {
        if (!settings.RecentLaunchesEnabled) return;
        var mark = new ProjectPlace(plan.Id, Key(plan), Math.Max(0, line), inNote, taskId, revision);
        settings.ProjectPlaces.RemoveAll(m => m.Id == plan.Id);
        settings.ProjectPlaces.Insert(0, mark);
        if (settings.ProjectPlaces.Count > LaunchHistory.Capacity)
            settings.ProjectPlaces.RemoveRange(LaunchHistory.Capacity, settings.ProjectPlaces.Count - LaunchHistory.Capacity);
    }
}
