using TodoApp.Models;

namespace TodoApp.Services;

public sealed class LaunchWorkspace
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<WorkspaceStep> Steps { get; set; } = [];

    public string? SmartListId { get; set; }
    public NoteLink? Note { get; set; }
    public bool Pinned { get; set; }
    public override string ToString() => Name;

    internal LaunchWorkspace Copy() => new()
    {
        Id = Id, Name = Name, Steps = [.. Steps], SmartListId = SmartListId, Note = Note, Pinned = Pinned
    };

    internal static void Normalize(LauncherData data)
    {
        data.Workspaces ??= [];
        data.Workspaces.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.Name));
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool pinned = false;
        foreach (var w in data.Workspaces)
        {
            if (pinned) w.Pinned = false;
            pinned |= w.Pinned;
            if (string.IsNullOrWhiteSpace(w.SmartListId)) w.SmartListId = null;
            if (w.Note is { } note)
                w.Note = string.IsNullOrWhiteSpace(note.FilePath) ? null :
                    note with { Line = Math.Max(0,note.Line), Quote = note.Quote ?? "" };
            if (string.IsNullOrWhiteSpace(w.Id) || !keys.Add(w.Id))
            {
                w.Id = Guid.NewGuid().ToString("N");
                keys.Add(w.Id);
            }
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            w.Steps = (w.Steps ?? []).Where(s => s != null && !string.IsNullOrWhiteSpace(s.ItemId)
                    && used.Add(s.ItemId))
                .Select(s => s with { DelaySeconds = Math.Clamp(s.DelaySeconds, 0, 60) }).ToList();
        }
    }

    internal async Task<HashSet<string>> RunAsync(Func<string, CancellationToken, Task<bool>> launch,
        IReadOnlySet<string>? retry, Action<string, string> status, CancellationToken ct)
    {
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in Steps.ToArray())
        {
            if (retry != null && !retry.Contains(step.ItemId)) continue;
            ct.ThrowIfCancellationRequested();
            status(step.ItemId, "Workspace.Starting");
            if (step.DelaySeconds > 0) await Task.Delay(TimeSpan.FromSeconds(step.DelaySeconds), ct);
            bool started;
            try { started = await launch(step.ItemId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                AppLog.Warn("Workspace.Start", "Could not open workspace entry", ex);
                started = false;
            }
            if (!started) failed.Add(step.ItemId);
            status(step.ItemId, started ? "Workspace.Started" : "Workspace.Failed");
        }
        return failed;
    }
}

public sealed record WorkspaceStep(string ItemId, int DelaySeconds = 0);
