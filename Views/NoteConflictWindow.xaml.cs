using System.Windows;

namespace TodoApp.Views;

public partial class NoteConflictWindow : ToolWindowBase
{
    internal bool ReplaceDisk { get; private set; }

    internal NoteConflictWindow(string path, string editor, string disk, bool allowReplace)
    {
        InitializeComponent();
        FileLabel.Text = path;
        Mine.Text = editor;
        Disk.Text = disk;
        ReplaceButton.IsEnabled = allowReplace;
    }

    void SaveCopy_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    void Replace_Click(object sender, RoutedEventArgs e)
    {
        ReplaceDisk = true;
        DialogResult = true;
    }
}
