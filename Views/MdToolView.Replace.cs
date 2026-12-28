using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed class NoteReplaceWindow : ToolWindowBase
{
    readonly TextBox _search, _value, _examples;
    readonly TextBlock _status;
    readonly CheckBox _matchCase, _selection;
    readonly Button _one, _all;
    readonly string _source;
    readonly int _start, _length;
    CancellationTokenSource? _request;
    NoteReplacement? _preview;
    internal NoteReplacement? Accepted { get; private set; }
    internal bool ReplaceAll { get; private set; }

    internal NoteReplaceWindow(Window owner, string source, int start, int length, string prior)
    {
        Owner = owner;
        Style = StyleOf("ToolWindow");
        Title = Loc.Get("Md.Replace");
        Width = 570; Height = 504; MinWidth = 412; MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _source = source; _start = start; _length = length;
        var seed = length is > 0 and <= 160 ? source.Substring(start, length) : "";
        bool single = seed.Length != 0 && seed.IndexOfAny(['\r', '\n']) < 0;
        _search = Input(L("查找文字", "Find"), single ? seed : prior, max: 2048);
        _value = Input(L("替换为", "Replace with"), max: 2048);
        _selection = Check(L("仅选区", "Selection only"), length > 0 && !single);
        _selection.IsEnabled = length > 0;
        _matchCase = Check(L("区分大小写", "Match case"));
        _status = Hint("");
        _examples = Input(L("替换预览", "Preview changes"), readOnly: true);
        _examples.AcceptsReturn = true;
        _examples.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _examples.VerticalAlignment = VerticalAlignment.Stretch;
        _examples.VerticalContentAlignment = VerticalAlignment.Top;
        _examples.TextWrapping = TextWrapping.Wrap;
        _one = new Button { Content = L("替换第一处", "Replace first"), Style = StyleOf("ChipBtn"), Margin = Gap };
        _all = new Button { Content = L("全部替换", "Replace all"), Style = StyleOf("AddBtn"), Margin = Gap };
        var cancel = new Button { Content = Loc.Get("Cancel"), Style = StyleOf("GhostBtn"), IsCancel = true, Margin = Gap };
        AutomationProperties.SetAutomationId(_search, "SearchText");
        AutomationProperties.SetAutomationId(_value, "ReplacementText");
        AutomationProperties.SetAutomationId(_all, "ReplaceAll");
        AutomationProperties.SetAutomationId(_one, "ReplaceOne");
        var header = Stack(
            Field(L("查找 · 按原文匹配", "Find literal text"), _search),
            Field(L("替换为 · 留空会删除匹配的文字", "Replace with · leave blank to remove matches"), _value),
            Row(_matchCase, _selection), _status);
        var footer = Row(cancel, _one, _all);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        var panel = new DockPanel { Margin = new Thickness(16, 12, 8, 6) };
        DockPanel.SetDock(header, Dock.Top); DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(header); panel.Children.Add(footer); panel.Children.Add(_examples);
        Content = panel;
        _one.Click += (_, _) => Accept(false);
        _all.Click += (_, _) => Accept(true);
        cancel.Click += (_, _) => DialogResult = false;
        _search.TextChanged += (_, _) => Preview();
        _value.TextChanged += (_, _) => Preview();
        _selection.Click += (_, _) => Preview();
        _matchCase.Click += (_, _) => Preview();
        Loaded += (_, _) => { if (_search.Text.Length == 0) _search.Focus(); else _value.Focus(); Preview(); };
        Closed += (_, _) => _request?.Cancel();
    }

    async void Preview()
    {
        _request?.Cancel();
        _preview = null;
        _all.IsEnabled = _one.IsEnabled = false;
        string needle = _search.Text, value = _value.Text;
        _examples.Clear();
        if (needle.Length == 0)
        {
            _status.Text = L("输入要查找的文字。修改仅应用到编辑器，可用 Ctrl+Z 撤销。",
                "Enter text to find. Changes stay in the editor. Ctrl+Z undoes the edit.");
            return;
        }
        bool local = _selection.IsChecked == true, exact = _matchCase.IsChecked == true;
        using var source = _request = new CancellationTokenSource();
        var token = source.Token;
        try
        {
            _status.Text = L("正在生成预览…", "Preparing preview…");
            await Task.Delay(115, token);
            var plan = await Task.Run(() => NoteReplacement.Inspect(_source, local ? _start : 0, local ? _length : _source.Length, needle, value, exact, token), token);
            if (token.IsCancellationRequested || !IsVisible) return;
            _preview = plan;
            _status.Text = plan.Count == 0 ? L("没有需要更改的文字。", "Nothing to replace.") :
                L($"将改动 {plan.Count:N0} 处 · 预览前 8 处 · Ctrl+Z 撤销",
                  $"{plan.Count:N0} changes · First 8 shown · Undo with Ctrl+Z");
            _examples.Text = plan.Examples;
            _examples.ScrollToHome();
            _all.IsEnabled = plan.Count > 0;
            _one.IsEnabled = plan.Count > 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) _status.Text = ex.Message; }
        finally { if (ReferenceEquals(_request, source)) _request = null; }
    }

    void Accept(bool all)
    {
        if (_preview is not { Count: > 0 } plan || plan.Needle != _search.Text || plan.Value != _value.Text) return;
        Accepted = plan; ReplaceAll = all;
        DialogResult = true;
    }
}

public partial class MdToolView
{
    bool _replaceVisible;
    async void ReplaceText_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        if (_replaceVisible || Window.GetWindow(this) is not { } owner) return;
        if (_readOnly || _fileLocked || Editor.IsReadOnly)
        {
            await ShowAlertAsync(Loc.Get("Md.Replace"), Loc.Get("Md.ReadOnlyFile"));
            return;
        }
        _replaceVisible = true;
        try
        {
            var revision = _editorRevision;
            var path = _file;
            var window = new NoteReplaceWindow(owner, Editor.Text, Editor.SelectionStart, Editor.SelectionLength, FindBox.Text);
            if (window.ShowDialog() != true || window.Accepted is not { } plan) return;
            if (revision != _editorRevision || path != _file || !ApplyNoteEdit(plan, window.ReplaceAll))
                await ShowAlertAsync(Loc.Get("Md.Replace"), Loc.Get("Actions.Stale"));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Notes.Replace", "Could not apply text changes.", ex);
            await ShowAlertAsync(Loc.Get("Md.Replace"), ex is InvalidDataException ? ex.Message : Loc.Get("Actions.Failed"));
        }
        finally { _replaceVisible = false; }
    }

    internal bool ApplyNoteEdit(NoteReplacement plan, bool all)
    {
        if (_readOnly || _fileLocked || Editor.IsReadOnly || _loading || plan.Original != Editor.Text || plan.Count < 1) return false;
        var edit = plan.Edit(all);
        if (_previewMode) EnterEditModeCore(persist: false);
        if (_previewMode || _fileLocked || _readOnly || Editor.Text != plan.Original) return false;
        CloseFindBar();
        using (Editor.DeclareChangeBlock())
        {
            Editor.Select(edit.Start, edit.Length);
            Editor.SelectedText = edit.Text;
        }
        Editor.Focus();
        Editor.Select(edit.Start, Math.Min(plan.Value.Length, Editor.Text.Length - edit.Start));
        int line = Editor.GetLineIndexFromCharacterIndex(edit.Start);
        if (line >= 0) Editor.ScrollToLine(line);
        return true;
    }
}
