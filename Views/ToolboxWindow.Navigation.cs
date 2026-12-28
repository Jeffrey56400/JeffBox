using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

public partial class ToolboxWindow
{
    sealed record Jump(string Icon, string Name, string Kind, Control? Control = null, string? Tool = null);
    readonly List<string> _previous = [], _following = [];
    readonly Dictionary<string, double> _scroll = [];
    readonly List<Jump> _commands = [];
    IInputElement? _priorFocus;
    bool _traveling, _blockRepeat;
    int _navigationId;

    void RememberPage(string? next)
    {
        var id = _active?.Item.Id ?? "";
        if (Body.Content == null) return;
        _scroll[id] = Viewport.VerticalOffset;
        if (_traveling || id == next) return;
        Remember(_previous, id);
        _following.Clear();
    }

    static void Remember(List<string> pages, string id)
    {
        if (pages.Count != 0 && pages[^1] == id) return;
        pages.Add(id);
        if (pages.Count > 32) pages.RemoveAt(0);
    }

    internal bool Travel(bool forward)
    {
        if (_active?.Running == true || FinderMask.IsVisible || ClosedForWork) return false;
        var from = forward ? _following : _previous;
        var to = forward ? _previous : _following;
        var origin = _active?.Item.Id ?? "";
        while (from.Count != 0)
        {
            var id = from[^1];
            from.RemoveAt(from.Count - 1);
            if (origin == id || Preferences.Disabled.Contains(id)) continue;
            _traveling = true;
            try
            {
                if (id.Length == 0) Home();
                else if (!TryOpen(id, null)) return false;
                Remember(to, origin);
                return true;
            }
            finally { _traveling = false; }
        }
        return false;
    }

    void RestoreScroll(string id, bool fresh)
    {
        int generation = ++_navigationId;
        if (fresh) _scroll.Remove(id);
        if (!_scroll.TryGetValue(id, out var offset) || offset < 1)
        {
            Viewport.ScrollToHome();
            return;
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (ClosedForWork || generation != _navigationId || (_active?.Item.Id ?? "") != id) return;
            Viewport.ScrollToVerticalOffset(offset);
            QueueActions();
        }));
    }

    void NavigationLabels()
    {
        static void Describe(Button button, string label)
        {
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
        }
        Describe(OpenFinder, L("查找本页操作或切换工具  Ctrl+F", "Find a control or switch tools  Ctrl+F"));
        Describe(ClearQuery, L("清除搜索  Esc", "Clear search  Esc"));
        Describe(CloseFinder, L("关闭查找", "Close finder"));
        Back.ToolTip = L("返回目录  Esc  ·  上一页  Alt+←", "Catalog  Esc  ·  Previous page  Alt+←");
        FinderTitle.Text = L("查找操作与工具", "Find a control or tool");
        FinderKeys.Text = L("↑↓ 选择   Enter 定位   Alt+←/→ 切换历史页面", "↑↓ Select   Enter Locate   Alt+←/→ Back or forward");
        FinderEmpty.Text = L("没有匹配项，试试按钮名或工具名。", "No matches. Try a button or tool name.");
        ResetPage.Content = L("重置本页…", "Reset page…");
        AutomationProperties.SetName(FinderQuery, FinderTitle.Text);
        AutomationProperties.SetName(FinderRows, L("匹配项", "Matches"));
        if (FinderMask.Visibility == Visibility.Visible) ReadCommands();
    }

    void ReadCommands()
    {
        _commands.Clear();
        ResetPage.Visibility = Vis(_active != null);
        ResetPage.IsEnabled = _active != null && _flow == null;
        ResetPage.ToolTip = _flow != null ? L("请先结束当前工作流程。", "Finish the active workflow first.") :
            L("重新打开本页，保留已保存的记录。", "Reopen this tool and keep saved records.");
        FinderTip.Text = ToolCoach.Hint(_active?.Item.Id);
        if (_active != null)
        {
            foreach (var c in ToolLabels.Controls(_active).OfType<Control>())
            {
                if (!c.IsVisible || !c.IsEnabled || !c.Focusable || Equals(c.Tag, "CalendarDay")) continue;
                string text = c switch
                {
                    ButtonBase { Content: string s } => s,
                    TextBox or ComboBox or ListBox or Slider => AutomationProperties.GetName(c),
                    _ => ""
                };
                if (string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetterOrDigit)) continue;
                if (c is ButtonBase && AutomationProperties.GetHelpText(c) is { Length: > 0 } context)
                    text = ToolLabels.Translate(context) + "  ·  " + text;
                _commands.Add(new(c is ButtonBase ? "\uE8B0" : "\uE70F", text, L("定位", "Locate"), c));
            }
        }
        FilterCommands();
    }

    void FilterCommands()
    {
        if (FinderMask.Visibility != Visibility.Visible) return;
        var query = FinderQuery.Text.Trim();
        var parts = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = _commands.Where(row => parts.All(word =>
            row.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Pinyin.GetInitials(row.Name).Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var item in ToolCatalog.Ordered(query, Preferences).Concat(ToolCatalog.More.Where(t => t.Score(parts) >= 0)))
        {
            if (Preferences.Disabled.Contains(item.Id) || item.Id == _active?.Item.Id) continue;
            rows.Add(new(item.Icon, item.Name, L("打开", "Open"), Tool: item.Id));
        }
        FinderRows.ItemsSource = rows;
        FinderRows.SelectedIndex = rows.Count == 0 ? -1 : 0;
        if (rows.Count > 0) FinderRows.ScrollIntoView(rows[0]);
        FinderEmpty.Visibility = Vis(rows.Count == 0);
    }

    internal void ShowFinder()
    {
        if (_active?.Running == true || ClosedForWork || _host.Presenting) return;
        if (FinderMask.Visibility != Visibility.Visible)
        {
            _priorFocus = Keyboard.FocusedElement;
            FinderMask.Visibility = Visibility.Visible;
            FinderQuery.Clear();
            ReadCommands();
            ToolSurface.IsHitTestVisible = false;
        }
        FinderQuery.Focus();
        FinderQuery.SelectAll();
    }

    internal void HideFinder(bool focus = true)
    {
        if (FinderMask.Visibility != Visibility.Visible) return;
        ToolSurface.IsHitTestVisible = true;
        FinderMask.Visibility = Visibility.Collapsed;
        FinderQuery.Clear();
        FinderRows.ItemsSource = null;
        _commands.Clear();
        if (focus)
        {
            if (_priorFocus is UIElement { IsVisible: true, IsEnabled: true } previous) previous.Focus();
            else Keyboard.Focus(this);
        }
        _priorFocus = null;
        QueueActions();
    }

    internal void JumpToSelection()
    {
        if (FinderRows.SelectedItem is not Jump row) return;
        HideFinder(false);
        if (row.Tool != null) { Open(row.Tool); return; }
        if (row.Control is not { IsEnabled: true, IsVisible: true } target) return;
        for (DependencyObject? parent = target; parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (ReferenceEquals(parent, _active))
            {
                target.BringIntoView();
                target.Focus();
                if (Motion.Enabled) target.BeginAnimation(OpacityProperty, Motion.Transition(.55, 1, 180));
                Report(L("已定位 · ", "Located · ") + row.Name);
                return;
            }
    }

    void Jump_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(FinderRows, source) is not ListBoxItem { IsSelected: true }) return;
        e.Handled = true;
        JumpToSelection();
    }
    void OpenFinder_Click(object sender, RoutedEventArgs e) => ShowFinder();
    void DismissFinder_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; HideFinder(); }
    void CloseFinder_Click(object sender, RoutedEventArgs e) => HideFinder();
    void FinderQuery_Changed(object sender, TextChangedEventArgs e) => FilterCommands();
    void ClearQuery_Click(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }

    void ResetPage_Click(object sender, RoutedEventArgs e)
    {
        if (_active is not { Running: false } page || _flow != null) return;
        var id = page.Item.Id;
        HideFinder();
        if (!page.Confirm(L("清空本页的临时输入、预览和撤销状态，重新打开工具？已保存的记录和其他页面不会变化。离开手机互传会停止会话。",
            "Clear this page's temporary inputs, previews and undo state? Saved records and other pages are kept. Leaving phone transfer ends sharing."),
            L("重置本页", "Reset this page"))) return;
        if (page != _active || page.Running || ClosedForWork) return;
        try
        {
            var fresh = new ToolPage(this, _host, page.Item);
            _pages[id] = fresh;
            page.OnLeave();
            _active = null;
            page.Dispose();
            _scroll.Remove(id);
            _traveling = true;
            var homeOffset = _scroll.GetValueOrDefault("");
            try { Open(id); _scroll[""] = homeOffset; }
            finally { _traveling = false; }
            Viewport.ScrollToHome();
        }
        catch (Exception ex) { Error(ex); }
    }

    bool NavigationKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_blockRepeat && key == Key.Enter && e.IsRepeat) return true;
        _blockRepeat = false;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right)
        {
            if (!e.IsRepeat) { HideFinder(); Travel(key == Key.Right); }
            return true;
        }
        if (FinderMask.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape) { if (!e.IsRepeat) HideFinder(); return true; }
            if (key == Key.Enter && (FinderQuery.IsKeyboardFocusWithin || FinderRows.IsKeyboardFocusWithin))
            {
                _blockRepeat = true;
                if (!e.IsRepeat) JumpToSelection();
                return true;
            }
            if (FinderQuery.IsKeyboardFocusWithin && key is Key.Down or Key.Up)
            {
                if (FinderRows.Items.Count == 0) return true;
                FinderRows.SelectedIndex = Math.Clamp(FinderRows.SelectedIndex + (key == Key.Down ? 1 : -1), 0, FinderRows.Items.Count - 1);
                FinderRows.ScrollIntoView(FinderRows.SelectedItem);
                return true;
            }
            return false;
        }
        if (key == Key.F1 || key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && _active != null)
        {
            ShowFinder();
            return true;
        }
        if (_active != null || _managing || !Query.IsKeyboardFocused && !IsKeyboardFocused) return false;
        if (key is not (Key.Down or Key.Up)) return false;
        var visible = _grids.SelectMany(g => g.Children.OfType<Button>()).Where(b => b.IsVisible && b.IsEnabled);
        var choice = key == Key.Down ? visible.FirstOrDefault() : visible.LastOrDefault();
        if (choice != null) { choice.Focus(); choice.BringIntoView(); }
        return true;
    }
}
