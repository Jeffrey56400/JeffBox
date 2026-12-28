using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class ChecklistWindow : ToolWindowBase
{
    readonly List<ChecklistRow> _rows;
    internal bool WithoutReminders => Silent.IsChecked == true;

    internal ChecklistWindow(string path, bool selection, List<ChecklistRow> rows)
    {
        InitializeComponent();
        _rows = rows;
        Document.Text = Loc.Get(selection ? "P.ExtractSelection" : "P.ExtractAll") + " · " + System.IO.Path.GetFileName(path);
        Document.ToolTip = path;
        Checklist.ItemsSource = rows;
        UpdateCount();
    }

    void UpdateCount()
    {
        int n = _rows.Count(r => r.CanChoose && r.Selected);
        ToggleNew.IsEnabled = _rows.Any(r => r.CanChoose && !r.Repeated);
        ToggleNew.Content = Loc.Get(_rows.Any(r => r.CanChoose && !r.Repeated && !r.Selected) ? "P.ExtractAllNew" : "P.ExtractNone");
        Create.IsEnabled = n > 0;
        Create.Content = Loc.F("P.ExtractCommit", n);
    }

    void ToggleRow(object sender, RoutedEventArgs args) => UpdateCount();

    void TextToggle(object sender, MouseButtonEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: ChecklistRow { CanChoose: true } item }) return;
        item.Selected = !item.Selected;
        Checklist.Items.Refresh();
        UpdateCount();
    }

    void SelectNew_Click(object sender, RoutedEventArgs args)
    {
        var candidates = _rows.Where(r => r.CanChoose && !r.Repeated).ToList();
        bool select = candidates.Any(r => !r.Selected);
        foreach (var row in candidates) row.Selected = select;
        Checklist.Items.Refresh();
        UpdateCount();
    }

    void Create_Click(object sender, RoutedEventArgs e)
    {
        if (Create.IsEnabled) DialogResult = true;
    }
}
