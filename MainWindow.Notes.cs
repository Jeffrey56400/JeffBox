using System.IO;
using System.Windows;
using Microsoft.Win32;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    internal async Task<bool> CreateLinkedTaskAsync(string input, NoteLink? note, EntryChoice choice = EntryChoice.Auto)
    {
        if (_saveSuppressedByRestore || TodoStorage.LastLoadFailed)
        {
            await Views.ThemeDialog.AlertAsync(Loc.Get("Notes.ToTask"), Loc.Get("Recovery.Protected"));
            return false;
        }
        string[] lines = input.Trim().Split(['\r', '\n'], 2);
        var title = choice == EntryChoice.Literal ? lines[0].Trim() : EntryPlan.SelectionTitle(lines[0]);
        if (title.Length == 0) return false;
        if (note != null && _all.SelectMany(v => v.Flatten()).FirstOrDefault(
                v => v.Item.Sources().Any(l => l.Matches(note))) is { } existing)
        {
            if (await Views.ThemeDialog.ConfirmAsync(Loc.Get("Notes.AlreadyLinked")) && FindVmById(existing.Id) is { } live)
                RevealTask(live);
            return false;
        }
        var now = DateTime.Now;
        var vm = CreateParsedTask(title, lines.Length == 2 ? lines[1].Trim() : "", note,
            EntryPlan.Parse(title, now, now.Date, choice));
        Attach(vm);
        _all.Insert(0, vm);
        ScheduleTodoSave();
        RescheduleReminderTimer();
        RevealTask(vm);
        return true;
    }

    static TodoViewModel CreateParsedTask(string title, string details, NoteLink? note, TodoQuickParseResult? preview = null)
    {
        var parsed = preview ?? TodoQuickParse.Parse(title, DateTime.Now);
        var item = new TodoItem
        {
            Text = parsed.Title.Length == 0 ? title : parsed.Title,
            Priority = parsed.Priority ?? 0,
            DueAt = parsed.DueAt,
            Remind = parsed.ReminderEnabled,
            Recurrence = parsed.Recurrence ?? TodoRecurrence.None,
            SourceNote = note,
            Details = details,
        };
        TodoQuery.SyncMonthlyAnchorDay(item, true);
        return new TodoViewModel(item);
    }

    internal IEnumerable<TodoViewModel> LinkedTasks(string filePath) =>
        _all.SelectMany(t => t.Flatten()).Where(t =>
            t.Item.Sources().Any(link => string.Equals(link.FilePath, filePath, StringComparison.OrdinalIgnoreCase)));

    internal void OpenLinkedTask(Guid id)
    {
        if (FindVmById(id) is { } task) RevealTask(task);
    }

    void RevealTask(TodoViewModel vm)
    {
        CloseOverlaysBeforeToolSwitch();
        SwitchTool(ToolTab.Todo);
        var root = vm;
        while (root.Parent is { } parent)
        {
            parent.IsExpanded = true;
            root = parent;
        }
        ApplyFilter();
        RevealNewlyCreated(_timelineMode ? vm : root);
        OpenDetail(vm);
    }

    async void SourceNoteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm is not { } task || task.Item.SourceNote is not { } note) return;
        var sources = task.Item.Sources().ToArray();
        if (sources.Length > 1)
        {
            var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = SourceNoteBtn,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxWidth = 430 };
            foreach (var source in sources)
            {
                var label = source.Quote?.Length > 0 ? source.Quote : Path.GetFileName(source.FilePath);
                var option = new System.Windows.Controls.MenuItem { Header = label.Replace("_","__"), ToolTip = source.FilePath };
                option.Click += async (_,_) => await ShowNoteSource(task,source);
                menu.Items.Add(option);
            }
            menu.IsOpen = true;
            return;
        }
        await ShowNoteSource(task,note);
    }

    async Task ShowNoteSource(TodoViewModel task, NoteLink note)
    {
        try
        {
            if (!await Task.Run(() => MdDraftStore.IsAcceptableDraftFilePath(note.FilePath)))
            {
                if (await Views.ThemeDialog.ConfirmAsync(Loc.Get("Notes.RelinkPrompt"), Loc.Get("Notes.Attach")))
                    await RelinkAsync(task,note);
                return;
            }
            if (_detailVm == task && await EnsureMdView().OpenAtAsync(note.FilePath, note.Line, note))
                SwitchTool(ToolTab.Md);
        }
        catch (Exception ex) { await ReportSourceErrorAsync(ex); }
    }

    async void RelinkNoteBtn_Click(object sender, RoutedEventArgs e)
    {
        try { if (_detailVm is { } task) await RelinkAsync(task); }
        catch (Exception ex) { await ReportSourceErrorAsync(ex); }
    }

    async Task RelinkAsync(TodoViewModel task, NoteLink? selected = null)
    {
        if ((selected ?? task.Item.SourceNote) is not { } note) return;
        var dlg = new OpenFileDialog { Filter = Loc.Get("FilterMd"), Title = Loc.Get("Notes.PickLink") };
        if (dlg.ShowDialog(this) != true || !MdDraftStore.IsAcceptableDraftFilePath(dlg.FileName)) return;
        int line = await Task.Run(() => note.Locate(MdFileIo.ReadSmart(dlg.FileName).Text));
        if (_detailVm != task) return;
        var replacement = note with { FilePath = dlg.FileName, Line = line, ManagedFolder = NoteLink.FolderOf(dlg.FileName) };
        if (task.Item.SourceNote == note)
        {
            task.Item.SourceNote = replacement;
            SourceNoteBtn.ToolTip = dlg.FileName;
        }
        else if (task.Item.AdditionalSources is { } links && links.IndexOf(note) is int i && i >= 0)
            links[i] = replacement;
        else return;
        ScheduleTodoSave(false);
    }

    static Task ReportSourceErrorAsync(Exception ex)
    {
        AppLog.Error("Todo.NoteLink", ex);
        return Views.ThemeDialog.AlertAsync(Loc.Get("Notes.Source"), Loc.Get("Notes.SourceError"));
    }
}
