using System.IO;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    internal async void ShowTemplates(MdToolView? editor = null, string? projectId = null)
    {
        if (!CanCapture || ThemeDialog.IsOpen || !IsEnabled) return;
        try
        {
            var projects = (_launchView?.Data ?? LauncherStorage.Load()).Workspaces;
            var options = projects.Select(p => new TemplateProject(p.Id, p.Name)).ToList();
            options.Insert(0, new("", Loc.Get("Tpl.Personal")));
            var window = new TemplatesWindow(this, options, projectId ?? _activeProject, editor) { Owner = this };
            if (window.ShowDialog() != true || !CanCapture) return;
            if (window.OpenNote is { } file) await ActivateSearchResultAsync(new(SearchKind.Note, file, "", ""));
            else editor?.FocusEditorAfterInsert();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Template.Open", "Unable to open template library.", ex);
            if (CanCapture) await ThemeDialog.AlertAsync(Loc.Get("Tpl.Title"), Loc.Get("Tpl.Protected"));
        }
    }

    internal QuickChange GenerateProjectNote(TemplatePlan plan, bool linkTasks)
    {
        if (!CanCapture || _suppressSave || linkTasks && TodoStorage.LastLoadFailed)
            return new(Loc.Get("Actions.Stale"));
        var note = JournalNote.Read(plan.Leaf);
        if (note.Version != "missing" || NoteHasEdits(note.PathName)) return new(Loc.Get("Tpl.Exists"));
        var rows = linkTasks ? plan.Tasks : [];
        if (rows.Count > 0)
        {
            var prior = LinkedTasks(note.PathName).SelectMany(t => t.Item.Sources()).ToList();
            if (rows.Any(r => prior.Any(p => p.Matches(r.Source)))) return new(Loc.Get("Actions.Linked"));
        }
        var reverseFile = note.Write(note.Compose(plan.Text), out var saved);
        Func<bool>? reverseTasks = null;
        if (rows.Count > 0)
        {
            var tasks = rows.Select(r => new TodoViewModel(new TodoItem { Text = r.Raw, SourceNote = r.Source, ProjectId = plan.ProjectId })).ToArray();
            var change = InsertTaskBatch(tasks, out _);
            if (change.Undo == null)
            {
                reverseFile();
                return change;
            }
            reverseTasks = change.Undo;
        }

        bool Undo()
        {
            if (!CanCapture || NoteHasEdits(note.PathName)) return false;
            note.Verify(saved);
            if (reverseTasks != null && !reverseTasks()) return false;
            return reverseFile();
        }
        return new(Loc.F("Tpl.Saved", rows.Count), Undo);
    }
}
