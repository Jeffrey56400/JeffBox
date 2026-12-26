using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class DesktopEdgeTests
{
    [Fact]
    public void NarrowFocusCard_KeepsProgressAndTimeReadable()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, Language = "en" }.Save();
        TodoStorage.Save([new TodoItem { Text="contract review",DueAt=DateTime.Today.AddHours(15) }]);
        TestWindow.With((w, _) =>
        {
            w.Width = 480;
            w.Height = 540;
            w.Show();
            WpfStaHost.Pump();
            var meta=(TextBlock)w.FindName("FocusMeta");
            var size=meta.ActualWidth;
            var probe=new TextBlock {Text=meta.Text,FontSize=meta.FontSize,FontFamily=meta.FontFamily};
            probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Assert.True(probe.DesiredSize.Width<=size+1,$"Clipped {meta.Text} ({probe.DesiredSize.Width} vs {size})");
            Assert.Contains("15:00",meta.Text);
        });
    }

    [Fact]
    public void HotPaletteQuery_DoesNotSplitTermsOrParseUrlsForEachItem()
    {
        using var sb = new SandboxScope();
        var apps = new LauncherData { Categories = [new LaunchCategory
            { Items = Enumerable.Range(0,500).Select(i => new LaunchItem { Name = $"启动 {i}", Path = $"https://example.org/{i}" }).ToList() }] };
        var service = new QuickSearch(Enumerable.Range(0,10000).Select(i =>
            new TodoItem { Text = $"财务报销 {i}", Details = "#项目" }), apps, [], new MdFolderIndex());
        const string query = "#项目 no-such-word";
        service.Query(query);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var rows = service.Query(query);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.DoesNotContain(rows, r => r.Kind is SearchKind.Todo or SearchKind.Shortcut);
        Assert.True(allocated < 180_000, $"Warm query allocated {allocated} bytes");
        Assert.Contains(service.Query("t: #项目   cwbx  9282"), r => r.Title == "财务报销 9282");
        Assert.Contains(service.Query("a: qd 498"), r => r.Title == "启动 498");
    }

    [Fact]
    public void FastCopy_NeedsInstallerMarkerAndUninstallerAndHonorsPortableMode()
    {
        using var sb=new SandboxScope();
        File.WriteAllText(sb.PathInData("unins000.exe"),"");
        Assert.False(UpdateInstaller.IsInstalledCopy(sb.DataDir,"SelfContainedFast",false));
        File.WriteAllText(sb.PathInData("JeffBox.installed"),"[JeffBox]\nChannel=Offline");
        Assert.True(UpdateInstaller.IsInstalledCopy(sb.DataDir,"SelfContainedFast",false));
        Assert.False(UpdateInstaller.IsInstalledCopy(sb.DataDir,"SelfContainedFast",true));
        Assert.Equal("JeffBox-Setup-1.4.0.exe",UpdateInstaller.AssetName("1.4.0","SelfContainedFast",true));
    }

    [Fact]
    public void NewlyOpenedNarrowMap_ShowsCurrentMonthBeforeAnyNavigation()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w,_) =>
        {
            var history = new ActivityWindow([]) { Width = 450, Height = 410,ShowActivated = false, Opacity = 0 };
            try
            {
                history.Show();
                WpfStaHost.Pump();
                var viewport=(ScrollViewer)history.FindName("Viewport");
                var map=(ActivityMap)history.FindName("Map");
                Assert.True(map.Cell(DateTime.Today).Right <= viewport.HorizontalOffset + viewport.ViewportWidth + 1);
            }
            finally { history.Close(); }
        });
    }
    [Fact]
    public void NarrowActivityView_KeepsSelectedDateOnscreen()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w,_) =>
        {
            var history = new ActivityWindow([]) { Width = 450, Height = 410,ShowActivated = false, Opacity = 0 };
            try
            {
                history.Show();
                history.Call("SelectDate", new DateTime(2024, 12, 31));
                history.UpdateLayout();
                WpfStaHost.Pump();
                var viewport = (ScrollViewer)history.FindName("Viewport");
                var map = (ActivityMap)history.FindName("Map");
                Assert.Equal(new DateTime(2024,12,31),map.Day);
                var cell = map.Cell(map.Day);
                Assert.True(cell.Right <= viewport.HorizontalOffset + viewport.ViewportWidth + 1);
                Assert.True(cell.Left >= viewport.HorizontalOffset - 1);
            }
            finally { history.Close(); }
        });
    }

    [Fact]
    public void PaletteAndSettings_DoNotAppearSelectedTogether()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w,_) =>
        {
            w.Show();
            w.Call("ShowSettings");
            WpfStaHost.Pump();
            bool Active(string name)
            {
                var button = (Button)w.FindName(name);
                var pill = (Border)button.Template.FindName("ActivePill", button);
                return pill.IsVisible;
            }
            Assert.True(Active("SettingsBtn"));
            Assert.False(Active("PaletteBtn"));
        });
    }

    [Fact]
    public void SmallPalette_KeepsSelectedSummaryBelowResults()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_,_) =>
        {
            var index = new MdFolderIndex();
            var window = new PaletteWindow(new QuickSearch([new(){ Text = "travel",Details="train ticket" }],new(),[],index),index)
                { Width=440,Height=400,ShowActivated=false,Opacity=0 };
            try
            {
                window.Show();
                ((TextBox)window.FindName("Query")).Text = "t:travel";
                var end = Environment.TickCount64 + 3000;
                while (((TextBlock)window.FindName("PreviewTitle")).Text != "travel" && Environment.TickCount64 < end)
                { Thread.Sleep(5); WpfStaHost.Pump(); }
                WpfStaHost.Pump();
                Assert.True(((TextBlock)window.FindName("PreviewDetail")).IsVisible);
                var list=(ListBox)window.FindName("Results");
                Assert.True(list.ActualHeight>=98);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Reader_NewDocumentExitsDistractionFreeMode()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w, _) =>
        {
            w.Show();w.SwitchMdCommand.Execute(null);
            var md=w.Field<MdToolView>("_mdView");
            md.Call("ToggleReading");
            var toolbar=(Border)md.FindName("CommandBarBorder");
            Assert.False(toolbar.IsVisible);
            ((Button)md.FindName("NewBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.True(toolbar.IsVisible);
            Assert.True(((TextBox)md.FindName("Editor")).IsVisible);
        });
    }
}
