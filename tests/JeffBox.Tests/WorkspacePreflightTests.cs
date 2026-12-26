using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class WorkspacePreflightTests
{
    [Fact]
    public async Task ChecksForExistingWindowsOnlyForUnambiguousExecutableTargets()
    {
        using var sb = new SandboxScope();
        var file = sb.PathInData("program.exe");
        File.WriteAllText(file,"test fixture only");
        int calls = 0;
        WindowMatch? Find(string path) { calls++; return new(42, new IntPtr(11), path, 1); }
        var ready = await WorkspacePreflight.CheckAsync(new() { Path = file },default,Find);
        Assert.Equal(TargetAvailability.ExistingWindow,ready.State);
        Assert.Equal(TargetAvailability.Ready,(await WorkspacePreflight.CheckAsync(new(){Path=file,Arguments="/open"},default,Find)).State);
        Assert.Equal(TargetAvailability.Ready,(await WorkspacePreflight.CheckAsync(new(){Path="https://example.org"},default,Find)).State);
        Assert.Equal(TargetAvailability.Missing,(await WorkspacePreflight.CheckAsync(new(){Path=file,WorkingDir=sb.PathInData("absent")},default,Find)).State);
        Assert.Equal(TargetAvailability.Missing,(await WorkspacePreflight.CheckAsync(null,default)).State);
        Assert.Equal(1,calls);
        Assert.False(await WorkspacePreflight.ActivateAsync(new(){Path=file},ready.Window!,default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>WorkspacePreflight.CheckAsync(new(){Path=file},new CancellationToken(true)));
    }

    [Fact]
    public void SkipAppliesToOneRunAndRelinkingPreservesPositionAndDelay()
    {
        using var sb = new SandboxScope();
        var w = new LaunchWorkspace { Name="Plan", Steps = [new("absent",33),new("a")] };
        LauncherStorage.Save(new LauncherData { Categories=[new(){Items=[
            new(){Id="a",Name="First",Path="https://example.org/a"},
            new(){Id="b",Name="Replacement",Path="https://example.org/b"} ]}], Workspaces=[w] });
        TestWindow.With((host,_) =>
        {
            var view = (LaunchToolView)host.Call("EnsureLaunchView")!;
            var dialog = new WorkspaceWindow(view,w.Id){Opacity=0,ShowActivated=false};
            var actions = new List<string>();
            LaunchToolView.StartProcessForTests = p=>actions.Add(p.FileName);
            try
            {
                dialog.Show();
                ActionRegressionTests.Until(()=>dialog.Field<CancellationTokenSource?>("_inspect")==null);
                var skip = (CheckBox)dialog.FindName("SkipStep");
                skip.IsChecked = true;
                dialog.Call("CheckChoice_Click",skip,new RoutedEventArgs());
                var run = dialog.RunAsync(false);
                ActionRegressionTests.Until(()=>run.IsCompleted);
                run.GetAwaiter().GetResult();
                Assert.Equal(["https://example.org/a"],actions);
                Assert.Empty(dialog.Field<HashSet<string>>("_skipped"));
                ((ListBox)dialog.FindName("Steps")).SelectedIndex = 0;
                ((ComboBox)dialog.FindName("Available")).SelectedIndex = 1;
                dialog.Call("RelinkStep_Click",dialog,new RoutedEventArgs());
                dialog.Call("Save_Click",dialog,new RoutedEventArgs());
                var saved = Assert.Single(LauncherStorage.Load().Workspaces);
                Assert.Equal(new WorkspaceStep("b",33),saved.Steps[0]);
                Assert.Equal("a",saved.Steps[1].ItemId);
            }
            finally { LaunchToolView.StartProcessForTests=null;dialog.Close(); }
        });
    }
}
