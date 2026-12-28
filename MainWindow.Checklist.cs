using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    internal QuickChange ImportChecklist(IEnumerable<ChecklistRow> entries, bool silent, out Guid? first)
    {
        first = null;
        var selected = entries.Where(r => r.Selected && r.CanChoose).ToArray();
        if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed ||
            selected.Length is 0 or > NoteChecklist.MaxRows ||
            selected.DistinctBy(r => (r.Source.FilePath, r.Source.Line)).Count() != selected.Length)
            return new(Loc.Get("P.ExtractStale"));

        var links = _all.SelectMany(t => t.Flatten()).SelectMany(v => v.Item.Sources()).ToLookup(l => l.Quote);
        if (selected.Any(r => links[r.Source.Quote].Any(link =>
            string.Equals(r.Source.FilePath, link.FilePath, StringComparison.OrdinalIgnoreCase) &&
            (link.Line == r.Source.Line || !r.Repeated) && link.Matches(r.Source))))
            return new(Loc.Get("P.ExtractStale"));
        var tasks = selected.Select(r => CreateParsedTask(r.Raw, "", r.Source,
            silent ? r.Plan with { ReminderEnabled = false } : r.Plan)).ToArray();
        return InsertTaskBatch(tasks,out first);
    }

    internal QuickChange InsertTaskBatch(TodoViewModel[] tasks, out Guid? first)
    {
        first = null;
        if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed || _batchingTodos ||
            tasks.Length is 0 or > NoteChecklist.MaxRows || tasks.DistinctBy(t => t.Id).Count() != tasks.Length ||
            tasks.Any(t => t.Parent != null || FindVmById(t.Id) != null)) return new(Loc.Get("P.ExtractStale"));
        var baseline = tasks.Select(t => OccurrenceSignature(t.Item)).ToArray();
        void Insert()
        {
            _batchingTodos = true;
            try
            {
                for (int i = tasks.Length - 1; i >= 0; i--)
                {
                    Attach(tasks[i]);
                    _all.Insert(0, tasks[i]);
                }
            }
            finally { _batchingTodos = false; }
        }
        void Remove()
        {
            _batchingTodos = true;
            try
            {
                foreach (var task in tasks)
                {
                    Detach(task);
                    _all.Remove(task);
                    _notified.Remove(task.Id);
                }
            }
            finally { _batchingTodos = false; }
        }
        bool Sync()
        {
            ScheduleTodoSave();
            ApplyFilter();
            RescheduleReminderTimer();
            return TodoStorage.TryFlush().Success;
        }
        bool Undo()
        {
            if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed ||
                tasks.Any(t => !_all.Contains(t) || _detailVm == t || _timedTask == t) ||
                !baseline.SequenceEqual(tasks.Select(t => OccurrenceSignature(t.Item)))) return false;
            var positions = tasks.Select(t => (Index: _all.IndexOf(t), Task: t)).OrderBy(t => t.Index).ToList();
            Remove();
            if (Sync()) { ForgetReminders(tasks); return true; }
            _batchingTodos = true;
            try
            {
                foreach (var pos in positions)
                {
                    Attach(pos.Task);
                    _all.Insert(pos.Index, pos.Task);
                }
            }
            finally { _batchingTodos = false; }
            Sync();
            return false;
        }
        Insert();
        if (!Sync())
        {
            Remove();
            Sync();
            return new(Loc.Get("Actions.Failed"));
        }
        first = tasks[0].Id;
        return new(Loc.F("P.ExtractOK", tasks.Length), Undo);
    }
}
