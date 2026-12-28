using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class CaptureWindow : ToolWindowBase
{
    readonly MainWindow _main;
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(450) };
    bool _dirty;
    bool _ended;

    internal CaptureWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        CaptureText.MaxLength = QuickCapture.MaxLength;
        try
        {
            var draft = QuickCapture.ReadDraft(out var choice);
            CapturePreview.Choice = choice;
            if (draft.Note) CaptureNote.IsChecked = true;
            CaptureText.Text = draft.Text;
            CaptureText.CaretIndex = CaptureText.Text.Length;
            ShowHint();
        }
        catch (Exception ex)
        {
            CaptureSave.IsEnabled = CaptureText.IsEnabled = CaptureNote.IsEnabled = CaptureTask.IsEnabled = false;
            ShowError(ex, "Capture.Protected");
            return;
        }
        _save.Tick += (_, _) => TrySaveDraft();
        CaptureText.TextChanged += (_, _) => QueueSave();
        CaptureNote.Checked += (_, _) => QueueSave();
        CaptureTask.Checked += (_, _) => QueueSave();
        CapturePreview.Changed += () => { QueueSave(); CaptureText.Focus(); };
        Loaded += (_, _) => CaptureText.Focus();
    }

    void ShowHint()
    {
        if (CaptureNote.IsChecked == true) CapturePreview.Visibility = Visibility.Collapsed;
        else
        {
            var raw = CaptureText.Text.TrimStart();
            int end = raw.AsSpan().IndexOfAny('\r', '\n');
            CapturePreview.Refresh(end < 0 ? raw : raw[..end], DateTime.Today);
        }
        Hint.Visibility = CapturePreview.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Hint.SetResourceReference(ForegroundProperty, "TextSub");
        Hint.Text = Loc.Get(CaptureNote.IsChecked == true ? "Capture.Path" : "Capture.Example");
    }

    void ShowError(Exception ex, string key = "Capture.Error")
    {
        AppLog.Warn("QuickCapture", key, ex);
        Hint.Visibility = Visibility.Visible;
        Hint.SetResourceReference(ForegroundProperty, "Danger");
        Hint.Text = Loc.Get(key);
    }

    void QueueSave()
    {
        if (_ended) return;
        ShowHint();
        _dirty = true;
        _save.Stop();
        _save.Start();
    }

    internal bool TrySaveDraft()
    {
        _save.Stop();
        if (!_dirty || _ended) return true;
        try
        {
            QuickCapture.WriteDraft(CaptureNote.IsChecked == true, CaptureText.Text, CapturePreview.Choice);
            _dirty = false;
            return true;
        }
        catch (Exception ex) { ShowError(ex); return false; }
    }

    void Inbox_Click(object sender, RoutedEventArgs e)
    {
        if (TrySaveDraft()) _main.ShowInbox(this);
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        if (AppPaths.IsSandbox) return;
        try { Process.Start(new ProcessStartInfo(QuickCapture.EnsureFolder()) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(ex); }
    }

    void CaptureKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        if (e.Key == Key.Enter && (Keyboard.Modifiers == ModifierKeys.Control ||
            Keyboard.Modifiers == ModifierKeys.None && CaptureText.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            if (!e.IsRepeat && CaptureSave.IsEnabled) Submit();
        }
    }

    void Save_Click(object sender, RoutedEventArgs e) => Submit();

    void Submit()
    {
        if (_ended || !_main.CanCapture) return;
        var text = CaptureText.Text;
        if (string.IsNullOrWhiteSpace(text)) { Hint.Text = Loc.Get("Capture.Empty"); return; }
        try
        {
            if (CaptureNote.IsChecked == true) QuickCapture.SaveNote(text);
            else if (!_main.SaveCapturedTask(text, CapturePreview.Choice))
            {
                Hint.Visibility = Visibility.Visible;
                Hint.Text = Loc.Get("Capture.Error");
                return;
            }
            // A failed draft cleanup must never lead to a second submission of a saved item.
            _ended = true;
            _save.Stop();
            try { QuickCapture.WriteDraft(false, ""); }
            catch (Exception ex) { AppLog.Warn("QuickCapture", "Cannot remove submitted draft.", ex); }
            Close();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    internal void EndSession()
    {
        _ended = true;
        _save.Stop();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_ended && !TrySaveDraft()) e.Cancel = true;
        base.OnClosing(e);
    }
}
