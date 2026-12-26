using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    internal bool HasBackupConflict(BackupChoice item) => item.Source switch
    {
        TodoItem task => _all.SelectMany(t => t.Flatten()).Any(t => t.Id == task.Id ||
            string.Equals(t.Text, task.Text, StringComparison.OrdinalIgnoreCase)),
        LaunchCategory group => EnsureLaunchView().Data.Categories.Any(c => c.Id == group.Id ||
            string.Equals(c.Name,group.Name,StringComparison.OrdinalIgnoreCase)),
        _ => false
    };

    internal async Task<bool> CopyBackupItemAsync(DataBackup.Selection source, BackupChoice item)
    {
        if (_shutdown.IsClosingCommitted || _saveSuppressedByRestore || !TrySaveSession()) return false;
        if (item.Kind == BackupPart.Draft)
        {
            await Task.Run(() => source.CopyDraft(item));
            return true;
        }
        if (item.Kind == BackupPart.Category)
        {
            var view = EnsureLaunchView();
            if (LauncherStorage.LastLoadFailed) return false;
            var copy = source.CopyCategory(item,view.Data);
            return view.AddRecoveredGroup(copy.Group,copy.Plans);
        }
        if (!CanCapture || TodoStorage.LastLoadFailed || _suppressSave) return false;
        var task = await Task.Run(() => source.CopyTask(item));
        if (!CanCapture || TodoStorage.LastLoadFailed || _suppressSave)
        {
            DataBackup.Selection.RollBackAssets(task);
            return false;
        }
        var node = new TodoViewModel(task);
        if (node.Flatten().Any(t => t.Level >= MaxTodoDepth))
        {
            DataBackup.Selection.RollBackAssets(task);
            return false;
        }
        if (HasBackupConflict(item)) node.Text = Loc.F("Parts.CopyName",node.Text);
        Attach(node);
        _all.Insert(0,node);
        ScheduleTodoSave();
        if (!TodoStorage.TryFlush().Success)
        {
            Detach(node);
            _all.Remove(node);
            ScheduleTodoSave();
            DataBackup.Selection.RollBackAssets(task);
            ApplyFilter();
            return false;
        }
        ApplyFilter();
        RescheduleReminderTimer();
        return true;
    }
}
