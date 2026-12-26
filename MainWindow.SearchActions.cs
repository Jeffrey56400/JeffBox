using System.IO;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

internal sealed record QuickChange(string Message, Func<bool>? Undo = null);

public partial class MainWindow
{
    internal QuickChange ChangeSearchTask(SearchResult result, DateTime? day = null, TimeSpan? time = null)
    {
        if (!CanCapture || TodoStorage.LastLoadFailed || _suppressSave || result.Kind != SearchKind.Todo || !Guid.TryParse(result.Key, out var id) ||
            FindVmById(id) is not { } vm || vm.IsDone != result.Completed || vm.Text != result.Title)
            return new(Loc.Get("Actions.Stale"));
        if (ReferenceEquals(_detailVm, vm)) CloseDetail();
        var due = vm.DueAt;
        var done = vm.IsDone;
        var completed = vm.CompletedAt;
        var anchor = vm.Item.MonthlyAnchorDay;
        var snooze = vm.Item.SnoozedUntil;
        if (day.HasValue)
        {
            if (done) return new(Loc.Get("Actions.Stale"));
            vm.DueAt = day.Value.Date + (time ?? due?.TimeOfDay ?? TimeSpan.FromHours(9));
        }
        else vm.IsDone = !done;
        var changedDue = vm.DueAt;
        var changedDone = vm.IsDone;
        var changedCompletion = vm.CompletedAt;
        var changedSnooze = vm.Item.SnoozedUntil;
        bool Reverse()
        {
            if (!CanCapture || FindVmById(id) != vm || vm.IsDone != changedDone || vm.DueAt != changedDue ||
                vm.CompletedAt != changedCompletion || vm.Item.SnoozedUntil != changedSnooze) return false;
            vm.DueAt = due;
            vm.IsDone = done;
            vm.Item.MonthlyAnchorDay = anchor;
            vm.Item.SnoozedUntil = snooze;
            vm.Item.CompletedAt = completed;
            ScheduleTodoSave();
            ApplyFilter();
            RescheduleReminderTimer();
            return TodoStorage.TryFlush().Success;
        }
        if (!TodoStorage.TryFlush().Success)
        {
            Reverse();
            return new(Loc.Get("Actions.Failed"));
        }
        return new(day.HasValue ? $"{Loc.Get("Actions.Saved")} · {vm.DueAt:g}" : Loc.Get("Actions.Saved"), Reverse);
    }

    internal QuickChange PinSearchShortcut(SearchResult row)
    {
        if (_shutdown.IsClosingCommitted || _saveSuppressedByRestore || row.Kind != SearchKind.Shortcut)
            return new(Loc.Get("Actions.Stale"));
        var view = EnsureLaunchView();
        var matches = view.Data.Categories.SelectMany(x => x.Items).Where(i => i.Id == row.Key).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Name != row.Title || matches[0].Path != row.Detail ||
            matches[0].DockPinned != row.Pinned) return new(Loc.Get("Actions.Stale"));
        var item = matches[0];
        int position = item.PinOrder;
        if (!item.DockPinned && LaunchCatalog.Pinned(view.Data).Take(8).Count() == 8)
            return new(Loc.Get("Dock.Full"));
        return view.SetSearchPin(item, !row.Pinned)
            ? new(Loc.Get(item.DockPinned ? "Actions.Pinned" : "Actions.Unpinned"),
                () => !_shutdown.IsClosingCommitted && item.DockPinned != row.Pinned && view.SetSearchPin(item, row.Pinned, position))
            : new(Loc.Get("Actions.Failed"));
    }

    internal QuickChange AddSearchTask(NoteLink link, string title, EntryChoice choice)
    {
        if (!CanCapture || string.IsNullOrWhiteSpace(title) || TodoStorage.LastLoadFailed || _suppressSave)
            return new(Loc.Get("Actions.Stale"));
        if (LinkedTasks(link.FilePath).Any(t => t.Item.SourceNote?.Matches(link) == true))
            return new(Loc.Get("Actions.Linked"));
        var now = DateTime.Now;
        var vm = CreateParsedTask(title.Trim(), "", link, EntryPlan.Parse(title, now, now.Date, choice));
        Attach(vm);
        _all.Insert(0, vm);
        ScheduleTodoSave();
        ApplyFilter();
        RescheduleReminderTimer();
        var original = OccurrenceSignature(vm.Item);
        bool Reverse()
        {
            if (!CanCapture || !_all.Contains(vm) || original != OccurrenceSignature(vm.Item)) return false;
            Detach(vm);
            _all.Remove(vm);
            _notified.Remove(vm.Id);
            ScheduleTodoSave();
            ApplyFilter();
            RescheduleReminderTimer();
            return TodoStorage.TryFlush().Success;
        }
        if (TodoStorage.TryFlush().Success) return new(Loc.Get("Actions.Added"), Reverse);
        Reverse();
        return new(Loc.Get("Actions.Failed"));
    }

    internal QuickChange SaveSearchRule(string query, string name)
    {
        var rule = new SmartList { Name = name.Trim(), Query = query.Trim(), Filter = "active" };
        if (_settings.SmartLists.Any(x => string.Equals(x.Name, rule.Name, StringComparison.OrdinalIgnoreCase)))
            return new(Loc.Get("Lists.Exists"));
        if (!ChangeList(rule)) return new(Loc.Get("Lists.NoChanges"));
        return new(Loc.F("Lists.Saved", rule.Name), () => ChangeList(rule, true));
    }
}
