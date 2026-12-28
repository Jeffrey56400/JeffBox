using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class TemplatesWindow : ToolWindowBase
{
    readonly TemplateLibrary _library = new();
    readonly MdToolView? _editor;
    readonly MainWindow _host;
    ProjectTemplate? _editing;
    (string Title, string Text) _initial;
    TemplatePlan? _plan;
    Action? _confirm;
    Func<bool>? _undo;
    bool _ready, _existing, _editMode;
    internal string? OpenNote { get; private set; }

    internal TemplatesWindow(MainWindow host, IReadOnlyList<TemplateProject> projects, string? active, MdToolView? editor)
    {
        _editor = editor;
        _host = host;
        InitializeComponent();
        Raw.MaxLength = QuickCapture.MaxLength;
        Day.SelectedDate = DateTime.Today;
        Day.RefreshLocale();
        Day.DatePicked += Preview;
        Project.ItemsSource = projects;
        Project.SelectedItem = projects.FirstOrDefault(p => p.Id == active) ?? projects.First();
        Insert.Visibility = Show(editor?.CanInsertSnippet == true);
        FromNote.Visibility = Show(editor != null && !string.IsNullOrWhiteSpace(editor.SelectedPattern));
        Browse(null);
    }

    static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    void Report(string text, bool error = false)
    {
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "TextSub");
        Status.Text = text;
        Status.ToolTip = text;
    }

    void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            AppLog.Warn("Templates", "Template action failed.", ex);
            Report(ex is InvalidDataException ? ex.Message : Loc.Get("Tpl.Error"), true);
        }
    }

    void Browse(ProjectTemplate? selected)
    {
        _ready = false;
        Patterns.ItemsSource = _library.Items.ToList();
        Patterns.SelectedItem = selected;
        if (Patterns.SelectedIndex < 0) Patterns.SelectedIndex = 0;
        _ready = true;
        ToggleEditor(false);
        Preview();
    }

    void ToggleEditor(bool active)
    {
        _editMode = active;
        NameControls.Visibility = Tokens.Visibility = Raw.Visibility = SaveRow.Visibility = Show(active);
        BrowseControls.Visibility = Manage.Visibility = PreviewPane.Visibility =
            OutputControls.Visibility = ActionRow.Visibility = Show(!active);
    }

    void ChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) Preview();
    }

    void Preview()
    {
        if (!_ready || _editMode) return;
        _plan = null;
        _undo = null;
        Undo.Visibility = Visibility.Collapsed;
        Generate.IsEnabled = Copy.IsEnabled = Insert.IsEnabled = false;
        LinkTasks.IsChecked = false;
        LinkTasks.IsEnabled = false;
        LinkTasks.Content = Loc.Get("Tpl.Empty");
        Rendered.Clear();
        if (Patterns.SelectedItem is not ProjectTemplate pattern || Project.SelectedItem is not TemplateProject workspace ||
            Day.SelectedDate is not DateTime date) { Report(Loc.Get("Tpl.NotReady")); return; }
        Edit.Content = Loc.Get(pattern.BuiltIn ? "Tpl.Clone" : "Tpl.Edit");
        Remove.Visibility = Show(!pattern.BuiltIn);
        Safe(() =>
        {
            var plan = TemplatePlan.Prepare(pattern, workspace, date);
            var path = JournalNote.FilePath(plan.Leaf);
            _existing = File.Exists(path);
            Rendered.Text = plan.Text;
            Rendered.ScrollToHome();
            LinkTasks.IsEnabled = !_existing && plan.Tasks.Count > 0;
            LinkTasks.Content = plan.Tasks.Count == 0 ? Loc.Get("Tpl.Empty") : Loc.F("Tpl.Both", plan.Tasks.Count);
            Report(_existing ? Loc.Get("Tpl.Exists") : Loc.Get("Box.AsNote") + " · " + date.ToString("yyyy-MM-dd") + " · " + workspace.Name);
            Status.ToolTip = path;
            Generate.Content = Loc.Get(_existing ? "Tpl.Open" : "Tpl.Add");
            Generate.IsEnabled = Copy.IsEnabled = Insert.IsEnabled = true;
            _plan = plan;
        });
    }

    void EditText(ProjectTemplate? source, string title, string content)
    {
        if (content.Length > QuickCapture.MaxLength) { Report(Loc.Get("Tpl.TooLong"), true); return; }
        _editing = source;
        ToggleEditor(true);
        TitleBox.Text = title;
        Raw.Text = content;
        _initial = (TitleBox.Text, Raw.Text);
        Report(Loc.Get("Tpl.TaskHint"));
        if (title.Length == 0) TitleBox.Focus();
        else Raw.Focus();
    }

    void New_Click(object sender, RoutedEventArgs e) => EditText(null, "", "");
    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Patterns.SelectedItem is not ProjectTemplate pattern) return;
        EditText(pattern.BuiltIn ? null : pattern, pattern.BuiltIn ? "" : pattern.Name, pattern.Content);
    }

    void FromNote_Click(object sender, RoutedEventArgs e)
    {
        if (_editor != null) EditText(null, "", _editor.SelectedPattern);
    }

    void Token_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: string token } || Raw.Text.Length + token.Length > QuickCapture.MaxLength) return;
        int position = Raw.SelectionStart + Raw.SelectionLength;
        Raw.Select(position, 0);
        Raw.SelectedText = token;
        Raw.CaretIndex = position + token.Length;
        Raw.Focus();
    }

    void SetConfirmation(string key, Action? yes)
    {
        _confirm = yes;
        ConfirmRow.Visibility = Show(yes != null);
        ActionRow.Visibility = Show(yes == null && !_editMode);
        SaveRow.Visibility = Show(yes == null && _editMode);
        BrowseControls.IsEnabled = Manage.IsEnabled = Tokens.IsEnabled = Raw.IsEnabled =
            TitleBox.IsEnabled = OutputControls.IsEnabled = yes == null;
        Report(yes == null ? "" : Loc.Get(key), yes != null);
    }

    void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var action = _confirm;
        SetConfirmation("", null);
        if (action != null) Safe(action);
    }
    void Keep_Click(object sender, RoutedEventArgs e) => SetConfirmation("", null);
    void Save_Click(object sender, RoutedEventArgs e)
    {
        void Save() => Browse(_library.Save(_editing, TitleBox.Text, Raw.Text));
        if (_editing == null) Safe(Save);
        else SetConfirmation("Tpl.ChangeAsk", Save);
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Patterns.SelectedItem is not ProjectTemplate { BuiltIn: false } pattern) return;
        SetConfirmation("Tpl.RemoveAsk", () => { _library.Remove(pattern); Browse(null); });
    }

    bool Dirty => _editMode && (TitleBox.Text, Raw.Text) != _initial;

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        void Back() => Browse(Patterns.SelectedItem as ProjectTemplate);
        if (Dirty) SetConfirmation("Tpl.DropAsk", Back);
        else Back();
    }

    void Window_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_confirm != null) Keep_Click(sender, e);
        else if (_editMode) Cancel_Click(sender, e);
        else Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Dirty && _host.CanCapture)
        {
            e.Cancel = true;
            SetConfirmation("Tpl.DropAsk", () => { _editMode = false; Close(); });
        }
        base.OnClosing(e);
    }

    void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (_plan != null && _editor?.InsertSnippet(_plan.Text) == true) DialogResult = true;
        else Report(Loc.Get("Tpl.BadInsert"), true);
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_plan == null) return;
        try { AppClipboard.SetText(_plan.Text); Report(Loc.Get("Tpl.Copied")); }
        catch (Exception ex) { AppLog.Warn("Template.Copy", "Clipboard unavailable.", ex); Report(Loc.Get("Calc.Clipboard"), true); }
    }

    void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_plan == null || !_host.CanCapture) return;
        Safe(() =>
        {
            if (_existing)
            {
                var path = JournalNote.FilePath(_plan.Leaf);
                if (!File.Exists(path) || FsWalk.IsLink(path)) { Preview(); Report(Loc.Get("Tpl.Stale"), true); return; }
                OpenNote = path;
                DialogResult = true;
                return;
            }
            var change = _host.GenerateProjectNote(_plan, LinkTasks.IsChecked == true);
            Preview();
            _undo = change.Undo;
            Undo.Visibility = Show(_undo != null);
            Report(change.Message, _undo == null);
        });
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        Safe(() =>
        {
            bool success = _undo?.Invoke() == true;
            Preview();
            Report(Loc.Get(success ? "Actions.Undone" : "Box.UnsafeUndo"), !success);
        });
    }
}
