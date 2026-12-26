using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ReadingTests
{
    [Fact]
    public void Reader_TracksViewportRestoresEditingAndNavigatesOnlyThisDocumentsLinks()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("review.md");
        var content = string.Join("\n", Enumerable.Range(1, 80).Select(n => $"## Part {n}\n\nDetails for section {n}.\n"));
        File.WriteAllText(path, content);
        var linked = new TodoItem { Text="linked action",SourceNote=NoteLink.Create(path,0,"Part 1") };
        TodoStorage.Save([linked,new TodoItem { Text="unrelated action",SourceNote=NoteLink.Create(sb.PathInData("other.md"),0,"Part 1") }]);
        TestWindow.With((w,_) =>
        {
            w.Show();
            w.SwitchMdCommand.Execute(null);
            var reader = w.Field<MdToolView>("_mdView");
            reader.Call("LoadFile",path,null);
            reader.Call("EnterEditModeCore", false);
            WpfStaHost.Pump();
            var toggle = Assert.IsType<Button>(reader.FindName("ReadingBtn"));
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.False(((FrameworkElement)reader.FindName("CommandBarBorder")).IsVisible);
            Assert.True(((FrameworkElement)reader.FindName("PreviewList")).IsVisible);
            var scroll = reader.Field<ScrollViewer>("_previewHost");
            scroll.ScrollToEnd();
            for (int i=0;i<5;i++) {reader.UpdateLayout(); WpfStaHost.Pump();}
            Assert.Equal("100%", ((TextBlock)reader.FindName("ReadingPercent")).Text);
            Assert.True(((ListBox)reader.FindName("OutlineList")).SelectedIndex >= 65);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.True(((TextBox)reader.FindName("Editor")).IsVisible);
            Assert.Equal(path,reader.DocumentPath);
            var related = (Button)reader.FindName("RelatedTasksBtn");
            related.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var item = Assert.Single(related.ContextMenu.Items.OfType<MenuItem>());
            Assert.Contains("linked action",item.Header!.ToString());
            related.ContextMenu.IsOpen=false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(linked.Id,w.Field<TodoViewModel>("_detailVm").Id);
        });
    }
}
