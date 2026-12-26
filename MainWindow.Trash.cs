using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    internal IReadOnlyList<TrashEntry> DeletedTasks()
    {
        var live = _all.SelectMany(t => t.Flatten()).Select(t => t.Id).ToHashSet();
        return TodoTrash.Read(DateTime.UtcNow).Where(t => !live.Contains(t.Task.Id)).ToArray();
    }

    void RelinkRestoredTask(Guid? sourceId, TodoViewModel restored)
    {
        if (sourceId is not Guid id || FindVmById(id)?.Item is not { } source) return;
        if (source.SpawnedNextId is Guid other && other != restored.Id && FindVmById(other) != null) return;
        source.SpawnedNextId = restored.Id;
        source.RecurrenceSpawned = true;
    }

    internal bool RestoreDeletedTask(TrashEntry entry)
    {
        if (_saveSuppressedByRestore || TodoStorage.LastLoadFailed || entry.ExpiresUtc <= DateTime.UtcNow)
            return false;
        if (_pendingUndo?.Any(e => e.Recovery?.Key == entry.Key) == true)
        {
            // The recovery center restores just the selected row, even after a bulk removal.
            CommitPendingUndo();
            if (_pendingUndo != null) return false;
        }
        var ids = _all.SelectMany(v => v.Flatten()).Select(v => v.Id).ToHashSet();
        if (TodoTrash.Walk(entry.Task).Any(t => !ids.Add(t.Id))) return false;
        if (entry.SourceId is Guid source && FindVmById(source)?.Item.SpawnedNextId is Guid next &&
            FindVmById(next) != null) return false;

        var node = new TodoViewModel(entry.Task);
        if (node.Flatten().Any(t => t.Level >= MaxTodoDepth)) return false;
        var parent = entry.ParentId is Guid pid ? FindVmById(pid) : null;
        while (parent != null && !CanMoveSubtreeTo(node, parent)) parent = parent.Parent;
        if (parent != null) node = new TodoViewModel(entry.Task, parent, parent.Level + 1);

        TodoTrash.CopyToLive(entry);
        Attach(node);
        var list = parent?.Children ?? _all;
        list.Insert(Math.Clamp(entry.Index, 0, list.Count), node);
        RelinkRestoredTask(entry.SourceId, node);
        ApplyFilter();
        ScheduleTodoSave();
        RescheduleReminderTimer();
        if (!TodoStorage.TryFlush().Success) return false;
        TodoTrash.Remove(entry.Key);
        return true;
    }
}
