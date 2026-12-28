using System.IO;
using System.Windows;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    string? _activeProject;
    bool _openingProject;

    internal int OpenProjectCount(SmartList rule)
    {
        var options = rule.Options;
        var now = DateTime.Now;
        var terms = TodoQuery.SplitTerms(options.Search);
        int count = 0;
        void Visit(TodoViewModel vm)
        {
            if (!vm.IsDone && TodoQuery.MatchNode(vm.Item, options, now, terms)) count++;
            for (int i = 0; i < vm.Children.Count; i++) Visit(vm.Children[i]);
        }
        for (int i = 0; i < _all.Count; i++) Visit(_all[i]);
        return count;
    }

    internal IEnumerable<LaunchWorkspace> SceneProjects()=>EnsureLaunchView().Data.Workspaces;
    internal string? ActiveProjectId=>_activeProject;
    internal ProjectScene SnapshotScene(string label,LaunchWorkspace? project,string? folder,string? tool,string? layout,bool includeFilter,bool includeNote)
    {
        var rule=includeFilter?(_settings.SmartLists.FirstOrDefault(x=>x.Id==project?.SmartListId)??SnapshotRule(label)):null;
        string? file=includeNote?project?.Note?.FilePath??CurrentProjectNote:null;
        bool current=file!=null && string.Equals(file,CurrentProjectNote,StringComparison.OrdinalIgnoreCase);
        return new(Guid.NewGuid(),label,project?.Id,rule,file,
            current?_mdView?.ProjectLine()??0:project?.Note?.Line??0,
            current?_mdView?.SavedRevision:null,folder,tool,layout,DateTime.Now);
    }

    internal async Task<bool> RestoreScene(ProjectScene scene,bool filter,bool note)
    {
        if(!CanCapture || Presenting || ThemeDialog.IsOpen)return false;
        var project=SceneProjects().FirstOrDefault(w=>w.Id==scene.Project);
        if(scene.Project!=null && project==null)throw new InvalidDataException(Loc.Get("Actions.Stale"));
        if(note && scene.File!=null)
        {
            scene.Validate(true,false);
            if(!await EnsureMdView().OpenAtAsync(scene.File,Math.Max(0,scene.Line),null,scene.Revision))return false;
            if(!CanCapture)return false;
        }
        ShowFromTray();
        CloseOverlaysBeforeToolSwitch();
        if(filter && scene.Filter!=null)UseSmartList(scene.Filter.Options);
        if(note && scene.File!=null)SwitchTool(ToolTab.Md);
        if(project!=null && !filter && !note){SwitchTool(ToolTab.Launch);EnsureLaunchView().ShowWorkspaces(project.Id);}
        _activeProject=project?.Id;
        return true;
    }

    internal string? CurrentProjectNote => _mdView?.DocumentPath;

    void SaveProjectPlace()
    {
        if (_activeProject == null || !_settings.RecentLaunchesEnabled || _launchView == null) return;
        var project = _launchView.Data.Workspaces.FirstOrDefault(p => p.Id == _activeProject);
        if (project == null) return;
        var prior = ProjectPlace.Find(_settings, project);
        if (prior == null) return;
        if (_tab == ToolTab.Md && project.Note != null && _mdView != null &&
           string.Equals(_mdView.DocumentPath, project.Note.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            ProjectPlace.Remember(_settings, project, true, _mdView.ProjectLine(), prior.Task, _mdView.SavedRevision);
        }
        else if (_tab == ToolTab.Todo && !_timelineMode && !_calMode && project.SmartListId != null &&
                _settings.SmartLists.FirstOrDefault(r => r.Id == project.SmartListId) is { } rule &&
                rule.Options == new TodoQueryOptions(_filter, _quickFilter, _searchQuery, _sortMode))
        {
            var task = _detailVm ?? ListItems.SelectedItem as TodoViewModel;
            var key = task != null && TodoQuery.MatchesNode(task.Item, rule.Options, DateTime.Now) ? task.Id : prior.Task;
            ProjectPlace.Remember(_settings, project, false, prior.Line, key, prior.Revision);
        }
    }

    internal async Task OpenProjectAsync(LaunchWorkspace project, string target)
    {
        if (_openingProject || !CanCapture || !IsEnabled || ThemeDialog.IsOpen) return;
        var launch = EnsureLaunchView();
        var matches = launch.Data.Workspaces.Where(w => w.Id == project.Id).Take(2).ToList();
        if (matches.Count != 1) return;
        var live = matches[0];
        _openingProject = true;
        try
        {
            var saved = ProjectPlace.Find(_settings, live);
            bool resume = target == "resume";
            if (resume)
                target = (saved?.InNote == true || live.SmartListId == null) && live.Note != null ? "note" :
                    live.SmartListId != null ? "list" : "tools";
            if (target == "tools") { launch.ShowWorkspaces(live.Id); return; }
            var rule = _settings.SmartLists.FirstOrDefault(r => r.Id == live.SmartListId);
            if (target == "list" && rule != null)
            {
                CloseOverlaysBeforeToolSwitch();
                UseSmartList(rule.Options);
                if (saved?.Task is Guid id && FindVmById(id) is { } vm &&
                    TodoQuery.MatchesNode(vm.Item, rule.Options, DateTime.Now))
                {
                    var root = vm;
                    while (root.Parent != null) root = root.Parent;
                    if (_view.Contains(root))
                    {
                        ListItems.SelectedItem = root;
                        ListItems.ScrollIntoView(root);
                    }
                }
                _activeProject = live.Id;
                ProjectPlace.Remember(_settings, live, false, saved?.Line ?? live.Note?.Line ?? 0, saved?.Task, saved?.Revision);
            }
            else if (target == "note" && live.Note is { } note &&
                await Task.Run(() => MdDraftStore.IsAcceptableDraftFilePath(note.FilePath)).WaitAsync(TimeSpan.FromSeconds(4)))
            {
                if (!CanCapture || !launch.Data.Workspaces.Contains(live)) return;
                var md = EnsureMdView();
                string? revision = resume ? saved?.Revision : null;
                if (!await md.OpenAtAsync(note.FilePath, saved?.Line ?? note.Line, note, revision)) return;
                CloseOverlaysBeforeToolSwitch();
                SwitchTool(ToolTab.Md);
                _activeProject = live.Id;
                ProjectPlace.Remember(_settings, live, true,
                    revision != null && revision == md.SavedRevision ? saved!.Line : note.Locate(md.DocumentText), saved?.Task, md.SavedRevision);
            }
            else
            {
                if (CanCapture && await ThemeDialog.ConfirmAsync(Loc.Get("P.Reopen"), Loc.Get("P.Rebind")))
                    launch.ShowWorkspaces(live.Id);
                return;
            }
            if (LaunchHistory.Record(_settings, LaunchHistory.Plan, live.Id)) _settings.Save();
        }
        catch (Exception ex)
        {
            AppLog.Error("Workspace.Resume", ex);
            if (CanCapture) await ThemeDialog.AlertAsync(Loc.Get("Workspace.Title"), Loc.Get("Actions.Failed"));
        }
        finally { _openingProject = false; }
    }
}
