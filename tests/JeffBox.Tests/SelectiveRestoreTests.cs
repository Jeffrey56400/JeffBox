using System.IO;
using System.IO.Compression;
using System.Text;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class SelectiveRestoreTests
{
    static string BuildBackup(SandboxScope scope)
    {
        var child=new TodoItem { Text="Child",Remind=true,DueAt=DateTime.Today.AddDays(1) };
        child.Details="![picture]("+Attachments.AddCopyBytes(child.Id,[1,4,0],".png")+")";
        var root=new TodoItem { Text="Project",Children=[child],SpawnedNextId=Guid.NewGuid(), RecurrenceSpawned=true };
        TodoStorage.Save([root,new TodoItem{Text="Other"}]);
        LauncherStorage.Save(new LauncherData {Categories=[
            new LaunchCategory{Name="Office",Items=[new LaunchItem{Id="a",Path="https://example.org",Name="Browser",DockPinned=true,LaunchCount=8}]},
            new LaunchCategory{Name="Private",Items=[new LaunchItem{Id="b",Path="https://example.net",Name="Another"}]}
        ],Workspaces=[
            new LaunchWorkspace{Name="Internal",Steps=[new("a",3)]},
            new LaunchWorkspace{Name="Both",Steps=[new("a"),new("b")]}
        ]});
        MdDraftStore.Save(null,Encoding.UTF8,"Draft in backup");
        Directory.CreateDirectory(MdDraftStore.DraftAssetsDir);
        File.WriteAllBytes(Path.Combine(MdDraftStore.DraftAssetsDir,"sample.png"),[1,4,0]);
        QuickCapture.WriteDraft(false,"My quick draft");
        var file=Path.Combine(scope.TempDir,"selection.zip");
        DataBackup.Export(file);
        return file;
    }

    [Fact]
    public void TaskRestorationKeepsTreeAndCopiesImagesUnderNewIdentifiers()
    {
        using var sb=new SandboxScope();
        string file=BuildBackup(sb);
        using var source=new DataBackup.Selection(file);
        Assert.True(source.Verified);
        var row=source.Items.Single(x=>x.Title=="Project");
        var original=(TodoItem)row.Source;
        using var dest=new SandboxScope();
        var copy=source.CopyTask(row);
        Assert.NotEqual(copy.Id,original.Id);
        var child=Assert.Single(copy.Children);
        Assert.NotEqual(child.Id,original.Children[0].Id);
        Assert.False(child.Remind);
        Assert.Null(copy.SpawnedNextId);
        Assert.False(copy.RecurrenceSpawned);
        string name=child.Details.Split('(')[1].TrimEnd(')');
        Assert.Equal(new byte[]{1,4,0}, File.ReadAllBytes(Attachments.GetPath(child.Id,name)!));
        Assert.Null(Attachments.GetPath(original.Children[0].Id,name));
        Assert.Empty(TodoStorage.Load());
    }

    [Fact]
    public void RestoreOnlyOneGroupRemapsSelfContainedPlansAndLeavesPinOrderAlone()
    {
        using var sb=new SandboxScope();
        string file=BuildBackup(sb);
        using var source=new DataBackup.Selection(file);
        using var dest=new SandboxScope();
        LauncherStorage.Save(new LauncherData{Categories=[new LaunchCategory { Name="Office", Items=[new LaunchItem {Id="a",Name="Keep",Path="https://example.com",DockPinned=true}] }]});
        TestWindow.With((host,_)=>{
            var work=host.CopyBackupItemAsync(source,source.Items.Single(x=>x.Title=="Office"));
            Until(()=>work.IsCompleted);
            Assert.True(work.Result);
            var data=LauncherStorage.Load();
            Assert.Equal(2,data.Categories.Count);
            Assert.Equal("Keep",data.Categories[0].Items.Single().Name);
            Assert.NotEqual("Office",data.Categories[1].Name);
            var shortcut=data.Categories[1].Items.Single();
            Assert.NotEqual("a",shortcut.Id);
            Assert.False(shortcut.DockPinned);
            Assert.Equal(new WorkspaceStep(shortcut.Id,3),Assert.Single(data.Workspaces.Single().Steps));
        });
    }

    [Fact]
    public void RestoringDraftNeverReplacesActiveTextOrSourceNote()
    {
        using var sb=new SandboxScope();
        var file=BuildBackup(sb);
        using var source=new DataBackup.Selection(file);
        using var dest=new SandboxScope();
        MdDraftStore.Save(null,Encoding.UTF8,"Original in progress");
        var saved=source.CopyDraft(source.Items.Single(x=>x.Title=="Draft in backup"));
        Assert.Equal("Draft in backup",saved.Data.Content);
        Assert.Null(saved.Data.FilePath);
        Assert.Equal("Original in progress",MdDraftStore.TryLoad()!.Content);
        Assert.Equal(new byte[]{1,4,0},File.ReadAllBytes(Path.Combine(dest.DataDir,"saved-drafts",saved.Id.ToString("N"),"assets","sample.png")));
        source.CopyDraft(source.Items.Single(x=>x.Title=="My quick draft"));
        Assert.Equal(2,MdDraftStore.History().Count);
        Assert.False(File.Exists(dest.PathInData("quick-notes/capture.draft")));
    }

    [Fact]
    public void UIShowsConflictAndKeepsBothTaskCopies()
    {
        using var sb=new SandboxScope();
        string file=BuildBackup(sb);
        using var dest=new SandboxScope();
        var original=new TodoItem { Text="Project",Details="unchanged" };
        TodoStorage.Save([original]);
        TestWindow.With((host,tasks)=>{
            var window=new RestoreItemsWindow(host,file){Opacity=0,ShowActivated=false};
            try
            {
                window.Show();
                var list=(System.Windows.Controls.ListBox)window.FindName("Choices");
                Until(()=>list.Items.Count>0);
                list.SelectedItem=list.Items.Cast<BackupChoice>().Single(x=>x.Title=="Project");
                Assert.NotEmpty(((System.Windows.Controls.TextBlock)window.FindName("Conflict")).Text);
                window.Call("CopyItem_Click",window,new System.Windows.RoutedEventArgs());
                Until(()=>window.Changed);
                Assert.Equal(2,tasks.Count);
                Assert.Equal(original.Id,tasks[1].Id);
                Assert.Equal("unchanged",tasks[1].Item.Details);
                Assert.Single(tasks[0].Children);
                Assert.Equal(2,TodoStorage.Load().Count);
            }
            finally {window.Close();}
        });
    }

    [Fact]
    public void FailedTaskWriteRollsBackOnlyTheCopiedImagesAndTask()
    {
        using var sb = new SandboxScope();
        string file=BuildBackup(sb);
        using var source = new DataBackup.Selection(file);
        using var dest = new SandboxScope();
        var original = new TodoItem { Text="My task" };
        string originalFile = Attachments.AddCopyBytes(original.Id,[1,9],".png")!;
        original.Details = "![]("+originalFile+")";
        TodoStorage.Save([original]);
        TestWindow.With((host,tasks) =>
        {
            using(File.Open(dest.PathInData("todos.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var copy=host.CopyBackupItemAsync(source,source.Items.Single(i=>i.Title=="Project"));
                Until(()=>copy.IsCompleted);
                Assert.False(copy.Result);
                Assert.Equal(original.Id,Assert.Single(tasks).Id);
            }
            Assert.True(TodoStorage.TryFlush().Success);
            Assert.Equal(original.Id,Assert.Single(TodoStorage.Load()).Id);
            Assert.Equal(new byte[]{1,9},File.ReadAllBytes(Attachments.GetPath(original.Id,originalFile)!));
            Assert.Single(Directory.GetDirectories(dest.PathInData("attachments")));
        });
    }

    [Fact]
    public void SelectiveRestoreValidatesTheWholeArchiveBeforeReadingAnyPart()
    {
        using var sb=new SandboxScope();
        string file=BuildBackup(sb);
        using (var zip=ZipFile.Open(file,ZipArchiveMode.Update))
        {
            using var w=new StreamWriter(zip.CreateEntry("../escape.md").Open());
            w.Write("bad");
        }
        Assert.Throws<InvalidDataException>(()=>new DataBackup.Selection(file));
        Assert.False(File.Exists(Path.Combine(sb.TempDir,"escape.md")));
    }
}
