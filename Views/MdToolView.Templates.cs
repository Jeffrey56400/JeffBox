using System.Windows;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class MdToolView
{
    void RefreshSelectionTools()
    {
        if(SelectionTools==null||Editor==null)return;
        SelectionTools.Visibility=Editor.SelectionLength>0 && !_previewMode && !_readOnly?Visibility.Visible:Visibility.Collapsed;
        NoteSelectionCard.Visibility=AppSettings.Current.Toolbox.Disabled.Contains("Cards")?Visibility.Collapsed:Visibility.Visible;
        StageSelection.Content=Loc.Get("Kit.SelClip");
    }
    async void StageSelection_Click(object sender,RoutedEventArgs e)
    {
        if(IsFileActionBusy || Editor.SelectionLength==0 || Window.GetWindow(this) is not MainWindow {CanCapture:true})return;
        try
        {
            var text=Editor.SelectedText;
            if(!string.IsNullOrWhiteSpace(_file) && !_dirty)
                text=System.IO.Path.GetFileName(_file)+" · L"+(LogicalLineAt(CurrentText,Editor.SelectionStart)+1)+Environment.NewLine+text;
            var count=new InboxSession().Add([InboxClip.Paste(text)]);
            StageSelection.Content=Loc.Get(count==0?"Box.Duplicate":"Kit.SelDone");
        }
        catch(Exception ex){await ShowAlertAsync(Loc.Get("Quick.Inbox"),ex.Message);}
    }

    void MakeCard_Click(object sender,RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        if (Window.GetWindow(this) is not MainWindow host || IsFileActionBusy) return;
        string selected=(!_previewMode && !_readOnly)?Editor.SelectedText:"";
        var selectedLine=!string.IsNullOrWhiteSpace(selected)?LogicalLineAt(CurrentText,Editor.SelectionStart):0;
        host.OpenToolbox("Cards",new ToolInput(selected,Source:_dirty||selected.Length==0?null:_file,Title:selectedLine.ToString()));
    }

    void TemplateButton_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        if (Window.GetWindow(this) is MainWindow host && !IsFileActionBusy) host.ShowTemplates(this);
    }

    internal void FocusEditorAfterInsert() => Editor.Focus();

    internal string SelectedPattern => !(_previewMode || _readOnly) && Editor.SelectionLength > 0
        ? Editor.SelectedText : CurrentText;

    internal bool CanInsertSnippet => IsLoaded && !_previewMode && !_readOnly && !_fileLocked && !_recoveringDraft &&
        !IsFileActionBusy && !Editor.IsReadOnly;

    internal bool InsertSnippet(string value)
    {
        if (!CanInsertSnippet) return false;
        var position = Editor.SelectionStart + Editor.SelectionLength;
        Editor.BeginChange();
        try
        {
            Editor.Select(position, 0);
            Editor.SelectedText = value;
            Editor.CaretIndex = position + value.Length;
        }
        finally { Editor.EndChange(); }
        return true;
    }
}
