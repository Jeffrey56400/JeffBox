using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    internal FrameworkElement? Results { get; private set; }
    internal void Exported(params string[] files)
    {
        if (!Alive || files.Length == 0) return;
        string label = Path.GetFileName(files[0]) + (files.Length == 1 ? "" : "  +" + (files.Length - 1));
        Track(new StudioResult(Guid.NewGuid(), DateTime.Now, Item.Id, label, files));
    }

    void Track(StudioResult row)
    {
        if (!Alive) return;
        var history = _host.Operations;
        history.Add(row);
        _owner.FlowOutput(row.Files);
        var next = Btn(L("下一步", "Use result"), () => Go("Actions", new ToolInput(Files: row.Files, Source: "result")));
        var preview = Btn(L("快看", "Preview"), () => Go("Peek", new ToolInput(Files: row.Files)));
        var save = Btn(L("加入收件箱", "To inbox"), () => ToInbox(row.Files));
        var open = Btn(L("定位", "Show"), () => OpenLocation(row.Files[0], true));
        var close = Btn("×", () => { Results = null; _owner.ResultBar.Content = null; });
        var names = Label(row.Name, 12, true, "Accent", new Thickness(2, 5, 8, 4));
        names.TextWrapping = TextWrapping.NoWrap; names.TextTrimming = TextTrimming.CharacterEllipsis;
        names.ToolTip = string.Join(Environment.NewLine, row.Files.Take(20));
        Results = Line(names, Row(preview, next, save, open, close));
        Results.Tag = row.Id;
        if (_owner.ActivePage == this)
        {
            _owner.ResultBar.Content = Results;
            Motion.Enter(_owner.ResultBar);
        }
        if (history.WriteError || history.ReadError) Say(L("已导出，历史仅保留在本次会话。", "Exported. History available in this session only."), true);
    }

    internal void ForgetResult(Guid id)
    {
        if (Results?.Tag is not Guid active || active != id) return;
        if (_owner.ResultBar.Content == Results) _owner.ResultBar.Content = null;
        Results = null;
    }

    void ToInbox(string[] paths)
    {
        if (paths.Length is 0 or > 40 || paths.Any(f => !File.Exists(f)))
            throw new InvalidDataException(L("每批可放入 1–40 个现有文件。", "Select 1–40 existing files."));
        if (paths.Length > 1 && !Confirm(string.Join(Environment.NewLine, paths.Select(Path.GetFileName)))) return;
        CopyToInbox(paths.Select(InboxClip.Reference).ToArray());
    }

    void BuildStudio(string id)
    {
        switch (id)
        {
            case "Desk": Desk(); break;
            case "Activity": Activity(); break;
            case "Peek": BuildPeek(); break;
            case "Week": Capacity(); break;
            case "Recipe": Recipes(); break;
            case "Scene": Scenes(); break;
            case "FindSetting": PreferencesPage(); break;
        }
    }
    partial void BuildPeek();
    partial void Capacity();
    partial void Recipes();
    partial void Scenes();
    partial void PreferencesPage();

    internal sealed record PendingReview(string Title, string Source, TableChange[] Rows);
    internal PendingReview? Review { get; private set; }
    sealed record PendingAction(string Key, string Title, string Summary, string Detail, Action Resume, ToolPage? Page = null, OutputWatcher? Watch = null)
    {
        public string Icon => ToolCatalog.Find(Key)?.Icon ?? "\uE823";
    }

    void Desk()
    {
        var shortcuts = new WrapPanel();
        foreach (var t in ToolCatalog.More.Where(t => t.Id != "Desk"))
        {
            var button = Btn(t.Name, () => Go(t.Id), false, "Studio" + t.Id);
            button.ToolTip = t.Summary; shortcuts.Children.Add(button);
        }
        var tasks = List(L("待处理事项", "Items to resume"), 255);
        tasks.ItemTemplate = (DataTemplate)_owner.FindResource("NextWork");
        var heading = Label("", 18, true);
        var origin = Hint("");
        var body = new StackPanel();
        var commands = new WrapPanel();
        var overview = Label("", 14, true, "Accent", new Thickness(0, 0, 0, 9));
        var detail = Sheet(Stack(heading, origin, body, commands));
        var display = new Grid();
        display.ColumnDefinitions.Add(new ColumnDefinition());
        display.ColumnDefinitions.Add(new ColumnDefinition());
        display.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        display.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        display.Children.Add(tasks); display.Children.Add(detail);
        void Resize()
        {
            bool wide = ActualWidth >= 640;
            display.ColumnDefinitions[0].Width = new GridLength(wide ? 2 : 1, GridUnitType.Star);
            display.ColumnDefinitions[1].Width = wide ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(detail, wide ? 1 : 0); Grid.SetRow(detail, wide ? 0 : 1);
            tasks.Height = wide ? 255 : 134;
        }
        SizeChanged += (_, _) => Resize();
        void Show()
        {
            body.Children.Clear(); commands.Children.Clear();
            if (tasks.SelectedItem is not PendingAction selected)
            {
                heading.Text = L("从资料开始", "Start with files");
                origin.Text = L("选几份资料，选择下一步。只有需要处理的事项才会出现在这里。", "Choose a file or start a job. This list stays empty otherwise.");
                commands.Children.Add(Btn(Loc.Get("Quick.Inbox"), () => _host.ShowInbox(_owner), true));
                commands.Children.Add(Btn(Loc.Get("Kit.ToolDrop"), () => _host.OpenDrop()));
                return;
            }
            heading.Text = selected.Title; origin.Text = selected.Detail;
            if (selected.Watch != null)
            {
                var status = Label("", 15, true, "Accent", Gap);
                status.DataContext = selected.Watch;
                status.SetBinding(TextBlock.TextProperty, "Status"); body.Children.Add(status);
            }
            if (selected.Page?.Review is { } review)
            {
                foreach (var row in review.Rows)
                {
                    var text = Label(row.Inspect(), 13, false, "TextBody", Gap);
                    text.TextTrimming = TextTrimming.CharacterEllipsis; text.MaxHeight = 52; text.ToolTip = row.Inspect();
                    body.Children.Add(text);
                }
                commands.Children.Add(Btn(L("标为已核对", "Mark reviewed"), () =>
                {
                    selected.Page.Review = null;
                    Refresh();
                }));
            }
            commands.Children.Add(Btn(L("继续处理", "Resume"), selected.Resume, true));
        }
        void Refresh()
        {
            var rows = new List<PendingAction>();
            foreach (var page in _owner.Reviews)
            {
                var info = page.Review!;
                rows.Add(new(page.Item.Id, info.Title, page.Item.Name, info.Source, () => Go(page.Item.Id), page));
            }
            foreach (var w in _host.Observers.Where(w => w.State != WatchState.Cancelled).OrderByDescending(w => w.Active).Take(15))
            {
                var details = string.Join(Environment.NewLine, new[] { w.Target.Name, w.Target.Output, w.Target.Pattern }.Where(s => !string.IsNullOrEmpty(s)));
                rows.Add(new("Watch", w.Title, w.Status, details, () => Go("Watch", new ToolInput(Source: "watch", Title: w.Id.ToString("N"))), Watch: w));
            }
            foreach (var page in _owner.Drafts.Where(p => p.Review == null))
                rows.Add(new(page.Item.Id, page.Item.Name, L("未保存编辑", "Unsaved changes"), page.Item.Summary, () => Go(page.Item.Id)));
            var hidden = _host.ToolSettings.Toolbox.Disabled;
            bool inventoryUnavailable = false;
            if (!hidden.Contains("Warranty") || !hidden.Contains("Home"))
            {
                var index = _host.ReminderIndex();
                if (index.Count > 0)
                {
                    List<LifeItem> assets;
                    try { assets = _owner.Assets.Value; }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
                    {
                        AppLog.Warn("Desk","Could not read inventory while collecting pending reminders.",ex);
                        inventoryUnavailable = true;
                        assets = [];
                    }
                    foreach (var asset in assets.Where(a=>a != null))
                        foreach (var change in _host.PlanReminders(asset, asset, index).Where(e => e.Different))
                        {
                            string key = change.Task.Item.LifeLink!.EndsWith("/loan", StringComparison.Ordinal) ? "Home" : "Warranty";
                            if (!hidden.Contains(key))
                                rows.Add(new(key, asset.Name, L("提醒待同步", "Reminder differs"), change.Summary, () => Go(key, new ToolInput(Source: asset.Id.ToString("N")))));
                        }
                }
            }
            int pending = rows.Count;
            var journal = _host.Operations;
            foreach (var item in journal.Recent.Take(6))
                rows.Add(new(item.Tool, item.Name, item.At.ToString("g") + " · " + (ToolCatalog.Find(item.Tool)?.Name ?? item.Tool),
                    string.Join(Environment.NewLine, item.Files.Take(6)), () => Go("Activity", new ToolInput(Source: item.Id.ToString("N")))));
            tasks.ItemsSource = rows;
            tasks.SelectedIndex = rows.Count > 0 ? 0 : -1;
            tasks.Visibility = Vis(rows.Count > 0);
            overview.Text = L($"工作台    {pending} 项待处理  ·  最近 {journal.Recent.Count} 项操作", $"Desk    {pending} to review  ·  {journal.Recent.Count} recent actions");
            Show(); Resize();
            if (journal.ReadError) Say(L("未能读取操作历史。原记录已保留，新操作仅在本次运行可见。", "History is unavailable. The saved file is intact. New actions are session only."), true);
            else if (inventoryUnavailable) Say(L("无法读取物品记录，暂未核对相关提醒。","Could not read inventory. Linked reminders were not checked."),true);
        }
        tasks.SelectionChanged += (_, _) => Show();
        tasks.MouseDoubleClick += (_, _) => Safe(() => { if (tasks.SelectedItem is PendingAction s) s.Resume(); });
        Add(Line(overview, Btn(L("刷新", "Refresh"), Refresh)), display,
            Heading(L("常用工作方式", "Shortcuts")), shortcuts);
        _languageChanged += () => { if (_owner.ActivePage == this) Refresh(); };
        _activate = _ => Refresh();
    }

    async Task<bool> Undo(StudioResult item, CancellationToken token)
    {
        var journal = _host.Operations;
        if (!item.CanUndo || !journal.Recent.Contains(item)) throw new InvalidDataException(Loc.Get("Box.UnsafeUndo"));
        var prompt = (item.Moved ? L("复原以下文件原来的位置和名称？", "Restore original file locations?") :
            L("将未修改的副本移入各自的 JeffBox-Undo 目录？原件保留。", "Move unchanged copies to their JeffBox-Undo folders? Originals are kept.")) +
            Environment.NewLine + item.Describe();
        if (!Confirm(prompt, Loc.Get("Actions.Undo"))) { Say(Loc.Get("Cancel")); return false; }
        await Task.Run(() => item.Undo(token), token);
        journal.MarkReversed(item.Id);
        _owner.ForgetResult(item);
        Say(Loc.Get("Actions.Undone")); return true;
    }

    void Activity()
    {
        var journal = _host.Operations;
        var keep = Check(L("跨重启保留最近 40 项的路径和撤销信息", "Retain paths and undo information for 40 actions"), journal.Persistent);
        if (journal.ReadError)
        {
            keep.IsEnabled = false;
            Add(Hint(L("历史文件无法读取，已保留原文件。新记录仅在本次运行可见。", "History could not be read. The original file is preserved. New actions are session only.")));
        }
        var list = List(L("历史操作", "Operations"), 192);
        var scope = Input(L("来源与撤销范围", "Files and undo scope"), lines: 5, readOnly: true);
        StudioResult Selected() => list.SelectedItem as StudioResult ?? throw new InvalidDataException(L("请选择一项操作。", "Select an action."));
        var query = Input(L("工具、文件名或路径", "Tool, file name or path"), max: 160);
        var filter = Combo(L("按操作状态筛选", "Filter by status"),
            [L("全部记录","All actions"), L("可撤销","Undo available"), L("未完成","Incomplete"), L("已撤销","Reverted")], 146);
        var count = Hint("");
        void Preview() { if (list.SelectedItem is StudioResult s) Go("Peek", new ToolInput(Files:s.Files)); }
        var actions = Row(Btn(L("只读快看", "Preview"), Preview),
            Btn(L("定位文件", "Locate"), () => { if (Selected().Files.FirstOrDefault() is string f) OpenLocation(f, true); }),
            Btn(L("交给下一步", "Next action"), () => Go("Actions", new ToolInput(Files: Selected().Files))),
            Btn(L("加入收件箱", "To inbox"), () => ToInbox(Selected().Files)));
        bool loading=false;
        Action? selectionChanged=null;
        var undo = WorkBtn(L("核对后撤销", "Review and undo"), async ct => {
            var r = Selected();
            if (await Undo(r, ct)) Refresh(r.Id.ToString("N"));
        }, true, "UndoOperation");
        var forget = Btn(L("移除此条", "Forget action"), () => {
            var r = Selected();
            if (!Confirm(L("移除这条记录和撤销信息？原文件将保留。", "Remove this entry and its undo information? Files are kept.") +
                Environment.NewLine + r.Name)) return;
            journal.Forget(r.Id);
            _owner.ForgetResult(r);
            Refresh();
        });
        var clear = Btn(L("清空全部记录", "Clear all history"), () => {
            if (!Confirm(L($"清空全部 {journal.Recent.Count} 条记录和撤销信息？包含筛选外的记录，文件保留。",
                $"Clear all {journal.Recent.Count} entries and undo information, including hidden ones? Files are kept."))) return;
            var old = journal.Recent.ToArray();
            journal.Clear();
            foreach (var item in old) _owner.ForgetResult(item);
            Refresh();
        });
        void Show()
        {
            var row = list.SelectedItem as StudioResult;
            scope.Text = row?.Describe() ?? "";
            scope.ScrollToHome();
            actions.IsEnabled = forget.IsEnabled = row != null;
            undo.IsEnabled = row?.CanUndo == true;
            clear.IsEnabled = journal.Recent.Count>0;
        }
        selectionChanged=Show;
        void Refresh(string? id = null)
        {
            if (loading) return;
            loading=true;
            try
            {
                if (id!=null) { query.Clear(); filter.SelectedIndex=0; }
                id ??= (list.SelectedItem as StudioResult)?.Id.ToString("N");
                var terms = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                bool Match(StudioResult r)
                {
                    if (filter.SelectedIndex switch { 1=> !r.CanUndo, 2=> !r.Failed, 3=> !r.Reversed, _=>false }) return false;
                    if (terms.Length==0) return true;
                    string title=r.ToString();
                    return terms.All(t=>title.Contains(t,StringComparison.OrdinalIgnoreCase) ||
                        r.Files.Any(p=>p.Contains(t,StringComparison.OrdinalIgnoreCase)) ||
                        r.Changes?.Any(c=>c.Source.Contains(t,StringComparison.OrdinalIgnoreCase))==true);
                }
                var rows = journal.Recent.Where(Match).ToArray();
                list.ItemsSource = rows;
                list.SelectedIndex = rows.Length==0 ? -1 : Math.Max(0,Array.FindIndex(rows,r=>r.Id.ToString("N")==id));
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
                count.Text = rows.Length==0 ? (journal.Recent.Count>0 ? L("没有匹配记录","No matches") : L("暂无记录","No actions")) :
                    $"{rows.Length} / {journal.Recent.Count}";
                keep.IsChecked = journal.Persistent;
                selectionChanged?.Invoke();
            }
            finally { loading=false; }
        }
        keep.Click += (_, _) => Safe(() =>
        {
            bool next = keep.IsChecked == true;
            keep.IsChecked = journal.Persistent;
            if (!Confirm(next ? L("将文件路径和校验值保存到本机记录，完整备份也会包含这些信息。", "Keep paths and checksums locally, including in backups.") :
                L("关闭留存并清空磁盘上的操作记录？不会影响文件。", "Stop remembering and clear saved history? Files are kept."))) return;
            bool old = journal.Persistent;
            journal.SetPersistence(next);
            if (!_owner.Persist(_host.ToolSettings.Toolbox with { KeepOperations = next })) { journal.SetPersistence(old); return; }
            Refresh();
        });
        list.SelectionChanged += (_, _) => { if (!loading) Show(); };
        query.TextChanged += (_, _) => Refresh();
        filter.SelectionChanged += (_, _) => Refresh();
        list.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space) { e.Handled = true; Safe(Preview); } };
        Add(keep, Hint(L("默认仅本次运行。仅支持撤销内容未变化的批量整理。", "Session only by default. Undo is limited to unchanged batches.")),
            Line(SearchField(query), filter), count, list, actions, scope, Row(undo,forget,clear));
        _activate = arg => Refresh(arg?.Source);
    }
}
