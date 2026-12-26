using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class QuickLaunchTests
{
    static void Finish(Task task)
    {
        var deadline = Environment.TickCount64 + 6000;
        while (!task.IsCompleted && Environment.TickCount64 < deadline) { Thread.Sleep(10); WpfStaHost.Pump(); }
        Assert.True(task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void Dock_PinsAcrossCategoriesAndKeepsRealLauncherIdsAcrossRestart()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, LauncherDockMode = "full" }.Save();
        LauncherStorage.Save(new LauncherData { SelectedCategory="c1",Categories =
        [
            new() { Id="c1", Name="first", Items=[new() { Id="a",Name="alpha", Path="https://example.org/a" }] },
            new() { Id="c2", Name="second", Items=[new() { Id="b",Name="beta", Path="https://example.org/b", LaunchCount=8 }] }
        ]});
        TestWindow.With((w,_) =>
        {
            w.Show();
            w.SwitchLaunchCommand.Execute(null);
            var view = w.Field<LaunchToolView>("_launchView");
            var dock = Assert.IsType<ItemsControl>(view.FindName("QuickDock"));
            Assert.Equal("beta", Assert.Single(dock.Items.OfType<LaunchToolView.TileVm>()).Name);
            ((ListBox)view.FindName("Tiles")).SelectedIndex = 0;
            ((MenuItem)view.FindName("TileDockItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(LauncherStorage.TryFlush().Success);
            Assert.Equal(["alpha","beta"],dock.Items.OfType<LaunchToolView.TileVm>().Select(t=>t.Name));
        });
        TestWindow.With((w,_) =>
        {
            var view = (LaunchToolView)w.Call("EnsureLaunchView")!;
            Assert.Equal("a", ((ItemsControl)view.FindName("QuickDock")).Items.OfType<LaunchToolView.TileVm>().First().Item.Id);
        });
    }

    [Fact]
    public void Workspace_CancellingDelayedStepKeepsRealFailuresRetryable()
    {
        using var sb = new SandboxScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories=[new LaunchCategory { Items=[new() {Id="b",Name="beta",Path="https://example.org"}] }],
            Workspaces=[new LaunchWorkspace {Name="work", Steps=[new("missing"),new("b",60)]}]
        });
        TestWindow.With((w,_) =>
        {
            var view = (LaunchToolView)w.Call("EnsureLaunchView")!;
            var dlg=new WorkspaceWindow(view,null) { Opacity=0,ShowInTaskbar=false,ShowActivated=false };
            int started=0;
            LaunchToolView.StartProcessForTests=_=>started++;
            try
            {
                dlg.Show();
                var run=dlg.RunAsync(false);
                var rows=(ListBox)dlg.FindName("Steps");
                var first=rows.Items[0];
                ((Button)dlg.FindName("Launch")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Finish(run);
                Assert.Equal(Visibility.Visible, ((Button)dlg.FindName("Retry")).Visibility);
                Finish(dlg.RunAsync(true));
                Assert.Equal(0,started);
                Assert.Same(first,rows.Items[0]);
                var bar=Assert.IsType<ProgressBar>(dlg.FindName("RunProgress"));
                Assert.Equal(1,bar.Value);
                Assert.Equal(2,bar.Maximum);
            }
            finally { LaunchToolView.StartProcessForTests=null; dlg.Close(); }
        });
    }
}
