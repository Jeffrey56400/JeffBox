using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    sealed record PickProject(LaunchWorkspace Workspace) { public override string ToString() => Workspace.Name; }
    partial void Scenes()
    {
        var store = new LocalRecord<List<ProjectScene>>("project-scenes", JournalContext.Default.ListProjectScene);
        var name = Input(L("现场名", "Scene name"), max: 80);
        var folder = Input(L("资料目录", "Working directory"));
        var project = Combo(L("项目工作区", "Workspace"), Array.Empty<object>());
        var layout = Combo(L("布局", "Layout"), Array.Empty<object>());
        var tool = Combo(L("工具", "Tool"), new object[] { L("不带工具", "No tool") }.Concat(ToolCatalog.All), 170);
        var rule = Check(L("记录任务筛选", "Remember filter"), true);
        var note = Check(L("记录笔记位置", "Link note"), true);
        var saved = List(L("已存现场", "Saved scenes"), 123);
        var preview = Hint("");
        var showFile = Check(L("恢复笔记", "Open note"), true);
        var showList = Check(L("恢复筛选", "Restore filter"), true);
        var showFolder = Check(L("打开目录", "Open folder"));
        var showLayout = Check(L("预览窗口位置", "Preview layout"), true);
        var showTool = Check(L("进入工具", "Open tool"), true);
        bool loading = false, modified = false;
        _draft = () => modified;
        void Changed() { if (!loading) modified = true; }
        name.TextChanged += (_, _) => Changed();
        folder.TextChanged += (_, _) => Changed();
        foreach (var box in new[] { project, layout, tool }) box.SelectionChanged += (_, _) => Changed();
        foreach (var flag in new[] { rule, note }) flag.Click += (_, _) => Changed();
        ProjectScene Current() => saved.SelectedItem as ProjectScene ?? throw new InvalidDataException(L("请选择现场", "Choose a scene"));
        void Refresh()
        {
            var last = saved.SelectedItem as ProjectScene;
            saved.ItemsSource = store.Value;
            saved.SelectedItem = store.Value.FirstOrDefault(s => s.Id == last?.Id) ?? store.Value.FirstOrDefault();
        }
        string Explain(ProjectScene scene)
        {
            var details = new List<string> { scene.Name + "   " + scene.Saved.ToString("g") };
            if (scene.Project != null) details.Add(L("工作区", "Workspace") + " · " + (_host.SceneProjects().FirstOrDefault(p => p.Id == scene.Project)?.Name ?? Loc.Get("Box.Missing")));
            if (scene.Filter != null) details.Add(L("筛选", "Filter") + " · " + scene.Filter.Query + "   " + scene.Filter.Filter + "   " + scene.Filter.Sort);
            if (scene.File != null) details.Add(L("笔记", "Note") + " · " + scene.File + "   L" + (scene.Line + 1));
            if (scene.Folder != null) details.Add(L("目录", "Folder") + " · " + scene.Folder);
            if (scene.Tool != null) details.Add(L("工具", "Tool") + " · " + ToolCatalog.Find(scene.Tool)?.Name);
            if (scene.Layout != null) details.Add(L("窗口布局", "Window layout") + " · " + scene.Layout);
            return string.Join(Environment.NewLine, details);
        }
        saved.SelectionChanged += (_, _) =>
        {
            var select = saved.SelectedItem as ProjectScene;
            preview.Text = select == null ? "" : Explain(select);
            showList.IsEnabled = select?.Filter != null; showFile.IsEnabled = select?.File != null;
            showFolder.IsEnabled = select?.Folder != null; showLayout.IsEnabled = select?.Layout != null;
            showTool.IsEnabled = select?.Tool != null;
        };
        void Save()
        {
            var title = Required(name.Text, L("名称", "Name"));
            var path = folder.Text.Trim().Length == 0 ? null : ToolFiles.LocalPath(folder.Text.Trim());
            var selected = (project.SelectedItem as PickProject)?.Workspace;
            var snap = _host.SnapshotScene(title, selected, path, (tool.SelectedItem as ToolboxItem)?.Id,
                (layout.SelectedItem as LayoutPreset)?.Name, rule.IsChecked == true, note.IsChecked == true);
            snap.Validate(false, true);
            var existing = store.Value.FirstOrDefault(p => p.Name.Equals(title, StringComparison.OrdinalIgnoreCase));
            if (!Confirm(Explain(snap) + Environment.NewLine +
                (existing == null ? L("将这些引用保存到本机？", "Save these references locally?") :
                    L("替换以下同名现场？", "Replace the following scene?") + Environment.NewLine + Explain(existing)))) return;
            store.Save([snap, .. store.Value.Where(p => !p.Name.Equals(title, StringComparison.OrdinalIgnoreCase))]);
            modified = false;
            Refresh(); saved.SelectedItem = snap; Say(Loc.Get("Actions.Saved"));
        }
        bool Use(CheckBox c) => c.IsEnabled && c.IsChecked == true;
        async Task Apply()
        {
            var item = Current();
            bool file = Use(showFile), dirs = Use(showFolder), filter = Use(showList), extra = Use(showTool), placement = Use(showLayout);
            if (!file && !dirs && !filter && !extra && !placement)
                throw new InvalidDataException(L("请先勾选要恢复的内容。","Choose at least one item to restore."));
            var plan = item with
            {
                File = file ? item.File : null,
                Folder = dirs ? item.Folder : null,
                Filter = filter ? item.Filter : null,
                Tool = extra ? item.Tool : null,
                Layout = placement ? item.Layout : null
            };
            if (plan.Tool != null && _host.ToolSettings.Toolbox.Disabled.Contains(plan.Tool)) throw new InvalidDataException(Loc.Get("Kit.Closed"));
            if (!Confirm(Explain(plan) + Environment.NewLine + L("不运行工作区启动项。窗口位置会单独预览确认。", "Shortcuts stay idle. Review window moves separately."))) return;
            plan.Validate(file, dirs);
            if (!await _host.RestoreScene(plan, filter, file)) { Say(Loc.Get("Cancel")); return; }
            if (dirs && plan.Folder != null) OpenLocation(plan.Folder);
            if (placement) _owner.PreviewScene(plan);
            else if (extra && plan.Tool != null) Go(plan.Tool, plan.Tool == "Paths" && plan.Folder != null ? new ToolInput(Files: [plan.Folder]) : null);
            else Say(Loc.Get("Actions.Saved"));
        }
        Add(Line(Field(L("现场名称", "Scene name"), name), Field(L("关联工作区", "Project"), project)),
            FolderField(L("项目目录 · 可选", "Project folder · optional"), folder),
            Line(Field(L("已存窗口布局", "Window layout"), layout), Field(L("上次工具", "Tool"), tool)),
            Row(rule, note, Btn(L("预览并保存现场", "Review and save"), Save, true)),
            Hint(L("优先使用关联项目的清单与笔记，未关联时取当前筛选和已打开笔记。", "Use the project's list and note when available, otherwise the current filter and note.")),
            saved, preview, Row(showList, showFile, showFolder, showTool, showLayout),
            Row(AsyncBtn(L("恢复所选", "Restore selected"), Apply, true),
                Btn(L("移除现场", "Remove scene"), () =>
                {
                    var item = Current(); if (!Confirm(L("只移除现场设置？", "Remove only this scene?"))) return;
                    store.Save(store.Value.Where(s => s.Id != item.Id).ToList()); Refresh();
                })));
        project.Width = 200;
        _activate = arg =>
        {
            if (modified)
            {
                if (arg?.Files?.FirstOrDefault() is string incoming && incoming != folder.Text)
                {
                    if (!Confirm(L("只替换项目目录并保留其他编辑？","Replace only the folder and keep your other edits?"))) { DeclineInput(); return; }
                    folder.Text = incoming;
                }
                return;
            }
            loading = true;
            try
            {
            var projects = _host.SceneProjects().Select(p => new PickProject(p)).ToArray();
            project.ItemsSource = new object[] { L("当前状态", "Current state") }.Concat(projects).ToArray();
            project.SelectedIndex = Array.FindIndex(projects, p => p.Workspace.Id == _host.ActiveProjectId) + 1;
            tool.SelectedIndex = Array.FindIndex(ToolCatalog.All, t => t.Id == _owner.PreviousTool) + 1;
            var layouts = new LocalRecord<List<LayoutPreset>>("window-layouts", JournalContext.Default.ListLayoutPreset);
            layout.ItemsSource = new object[] { L("不调整窗口", "Keep window positions") }.Concat(layouts.Value).ToArray(); layout.SelectedIndex = 0;
            if (arg?.Files?.FirstOrDefault() is string dir) folder.Text = dir;
            Refresh();
            }
            finally { loading = false; }
        };
    }
}

public partial class ToolboxWindow
{
    internal void PreviewScene(ProjectScene scene)
    {
        Open("Layout", new ToolInput(Source: "scene", Title: scene.Layout));
        if (_active?.Item.Id != "Layout" || scene.Tool == null || scene.Tool == "Layout") return;
        var next = new Button
        {
            Content = ToolUi.L("返回项目工具", "Continue to tool") + " · " + ToolCatalog.Find(scene.Tool)?.Name,
            Style = ToolUi.StyleOf("ChipBtn"),
            Margin = ToolUi.Gap
        };
        next.Click += (_, _) =>
        {
            ResultBar.Content = null;
            Open(scene.Tool, scene.Tool == "Paths" && scene.Folder != null ? new ToolInput(Files: [scene.Folder]) : null);
        };
        ResultBar.Content = next;
    }
}
