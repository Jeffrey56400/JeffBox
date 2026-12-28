using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class LaunchToolView
{
    bool? _narrowExpansion;
    bool _projectNarrow;
    LaunchWorkspace? _featured;
    string? _projectTitle;

    internal void RefreshProject()
    {
        if (_featured != null && !_data.Workspaces.Contains(_featured)) _narrowExpansion = null;
        _featured = _data.Workspaces.FirstOrDefault(w => w.Pinned);
        if (_featured == null) { ProjectRibbon.Visibility = Visibility.Collapsed; return; }
        var plan = _featured;
        _projectTitle = plan.Name;
        var settings = AppSettings.Current;
        var rule = settings.SmartLists.FirstOrDefault(r => r.Id == plan.SmartListId);
        var host = Window.GetWindow(this) as MainWindow;
        ProjectTasks.Visibility = plan.SmartListId != null ? Visibility.Visible : Visibility.Collapsed;
        ProjectTasks.Content = rule != null && host != null ? Loc.F("P.WorkCount", host.OpenProjectCount(rule)) :
            rule?.Name ?? Loc.Get("P.Lost");
        ProjectTasks.ToolTip = rule?.Name ?? Loc.Get("P.Rebind");
        ProjectCompactCount.Content = ProjectTasks.Content;
        ProjectCompactCount.ToolTip = ProjectTasks.ToolTip;
        ProjectFilename.Text = plan.Note != null ? Path.GetFileName(plan.Note.FilePath) : "";
        ProjectFile.Visibility = plan.Note != null ? Visibility.Visible : Visibility.Collapsed;
        ProjectFile.ToolTip = plan.Note?.FilePath;
        ProjectTools.Content = Loc.F("P.Tools", plan.Steps.Count);
        var mark = ProjectPlace.Find(settings, plan);
        ProjectContinue.ToolTip = mark == null ? Loc.Get("P.LinkInfo") : mark.InNote ?
            Loc.F("P.ReturnNote", (long)mark.Line + 1) : Loc.Get("P.ReturnList");
        FitProject();
    }

    void FitProject()
    {
        if (_featured == null || FocusHome || IsSearching || EditPanel.Visibility == Visibility.Visible)
        {
            ProjectRibbon.Visibility = Visibility.Collapsed;
            return;
        }
        double width = LayoutShell.ActualWidth - (_sidebar ? 168 : 0);
        bool small = _appearance.Adaptive && (width < 615 || LayoutShell.ActualHeight < 526);
        if (small != _projectNarrow)
        {
            _narrowExpansion = null;
            _projectNarrow = small;
        }
        bool folded = small ? _narrowExpansion != true : AppSettings.Current.ProjectCollapsed;
        ProjectRibbon.Visibility = Visibility.Visible;
        ProjectRibbon.Height = folded ? 45 : 88;
        ProjectLinks.Visibility = ProjectCaption.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        ProjectArt.Visibility = folded || SystemParameters.HighContrast || AppSettings.Current.LowPowerMode || !_appearance.Scenery
            ? Visibility.Collapsed : Visibility.Visible;
        ProjectTemplates.Visibility = width < 500 ? Visibility.Collapsed : Visibility.Visible;
        ProjectTitle.FontSize = folded ? 13.5 : 17;
        ProjectCompactCount.Visibility = folded && _featured.SmartListId != null ? Visibility.Visible : Visibility.Collapsed;
        ProjectTitle.Text = _projectTitle;
        ProjectFile.Visibility = _featured.Note != null ? Visibility.Visible : Visibility.Collapsed;
        ProjectFile.MaxWidth = width < 520 ? 92 : 185;
        ProjectFilename.MaxWidth = width < 520 ? 56 : 146;
        ProjectTools.Visibility = width < 545 && _featured.Note != null && _featured.SmartListId != null
            ? Visibility.Collapsed : Visibility.Visible;
        ProjectToggle.Content = folded ? "\uE70D" : "\uE70E";
        ProjectToggle.ToolTip = Loc.Get(folded ? "P.Expand" : "P.Fold");
        AutomationProperties.SetName(ProjectToggle, ProjectToggle.ToolTip.ToString()!);
    }

    void ToggleProject_Click(object sender, RoutedEventArgs e)
    {
        if (_projectNarrow) _narrowExpansion = _narrowExpansion != true;
        else
        {
            var settings = AppSettings.Current;
            settings.ProjectCollapsed = !settings.ProjectCollapsed;
            settings.Save();
        }
        FitProject();
    }

    void ProjectTemplates_Click(object sender, RoutedEventArgs e)
    {
        if (_featured == null || _modalOpBusy || _savingEdit || ThemeDialog.IsOpen) return;
        if (Window.GetWindow(this) is MainWindow host) host.ShowTemplates(projectId: _featured.Id);
    }

    async void Project_Click(object sender, RoutedEventArgs e)
    {
        if (_featured == null || sender is not Button { CommandParameter: string target } ||
            _modalOpBusy || _savingEdit || ThemeDialog.IsOpen) return;
        if (target == "tools") ShowWorkspaces(_featured.Id);
        else if (Window.GetWindow(this) is MainWindow host) await host.OpenProjectAsync(_featured, target);
    }
}
