using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class RestoreItemsWindow : ToolWindowBase
{
    readonly MainWindow _host;
    DataBackup.Selection? _source;
    bool _closed;
    bool _busy;
    internal bool Changed { get; private set; }

    internal RestoreItemsWindow(MainWindow host, string file)
    {
        _host = host;
        InitializeComponent();
        Closing += (_, e) => e.Cancel = _busy;
        Closed += (_, _) => { _closed = true; if (!_busy) _source?.Dispose(); };
        Loaded += async (_, _) =>
        {
            Notice.Text = Loc.Get("Recovery.Reading");
            try
            {
                var selection = await Task.Run(() => new DataBackup.Selection(file));
                if (_closed) { selection.Dispose(); return; }
                _source = selection;
                Filter_Changed(this, null!);
                Filter.Focus();
            }
            catch (Exception ex)
            {
                AppLog.Error("Recovery.Selection",ex);
                Notice.Text = Loc.Get("Recovery.Bad");
            }
        };
    }

    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (_source == null || _busy) return;
        string query = Filter.Text.Trim();
        Choices.ItemsSource = _source.Items.Where(i => i.Title.Contains(query,StringComparison.OrdinalIgnoreCase) ||
            i.Label.Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
        Choices.SelectedIndex = Choices.Items.Count > 0 ? 0 : -1;
        Notice.Text = Choices.Items.Count == 0 ? Loc.Get("Parts.Empty") :
            Loc.F("Parts.Count",Choices.Items.Count) + " · " + Loc.Get(_source.Verified ? "Recovery.Verified" : "Recovery.Legacy");
    }

    void Choice_Changed(object sender, SelectionChangedEventArgs e)
    {
        var item = Choices.SelectedItem as BackupChoice;
        NameLine.Text = item?.Title.Trim() ?? "";
        Details.Text = item?.Detail ?? "";
        Conflict.Text = item != null && _host.HasBackupConflict(item) ? Loc.Get("Parts.Match") : "";
        Hint.Text = item == null ? "" : Loc.Get("Parts." + item.Kind + "Hint");
        CopyItem.IsEnabled = item != null && !_busy;
    }

    async void CopyItem_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _source == null || Choices.SelectedItem is not BackupChoice item) return;
        _busy = true;
        Choices.IsEnabled = Finish.IsEnabled = Filter.IsEnabled = CopyItem.IsEnabled = false;
        Notice.Text = Loc.Get("Parts.InProgress");
        bool copied = false;
        try
        {
            copied = await _host.CopyBackupItemAsync(_source,item);
            Changed |= copied;
            Notice.Text = Loc.Get(!copied ? "Recovery.Failed" :
                item.Kind == BackupPart.Draft ? "Parts.CopiedDraft" : "Parts.Copied");
        }
        catch (Exception ex)
        {
            AppLog.Error("Recovery.CopyItem",ex);
            Notice.Text = Loc.Get("Recovery.Failed");
        }
        finally
        {
            _busy = false;
            if (_closed) _source.Dispose();
            else
            {
                Choices.IsEnabled = Finish.IsEnabled = Filter.IsEnabled = true;
                CopyItem.IsEnabled = !copied;
            }
        }
    }
}
