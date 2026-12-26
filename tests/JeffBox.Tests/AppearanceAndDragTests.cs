using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class AppearanceAndDragTests
{
    [Fact]
    public async Task LocalAppArtworkIsFrozenAndReusedAcrossSizes()
    {
        using var sb = new SandboxScope();
        string path=Path.Combine(Environment.SystemDirectory,"notepad.exe");
        var icon=await IconExtract.GetTileIconAsync(path,"");
        Assert.NotNull(icon);
        Assert.True(icon.IsFrozen);
        Assert.InRange(icon.PixelWidth,16,256);
        Assert.Same(icon,await IconExtract.GetTileIconAsync(path,""));
    }

    [Fact]
    public void DefaultSearchIsCompactOnlyForGlobalAndAnExplicitOptOutSurvives()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),"""{"FirstRunGuideShown":true}""");
        Assert.True(AppSettings.Load().CompactGlobalSearch);
        new AppSettings { FirstRunGuideShown = true, CompactGlobalSearch = false }.Save();
        Assert.False(AppSettings.Load().CompactGlobalSearch);
        TestWindow.With((host,_) =>
        {
            host.Show();
            host.Field<AppSettings>("_settings").CompactGlobalSearch = true;
            bool? owned = null;
            host.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                var win = host.Field<PaletteWindow?>("_activePalette");
                owned = win?.Owner == host;
                win?.Close();
            });
            host.Call("OpenPalette");
            Assert.True(owned);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LivePreviewUsesExistingArtworkAndOnlyWritesOnApply(bool apply)
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown=true, Theme="light" }.Save();
        LauncherStorage.Save(new() { Categories = [new() { Items = [
            new() { Name="Test",Path="https://example.org" }] }] });
        TestWindow.With((host,_) =>
        {
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var view = host.Field<LaunchToolView>("_launchView");
            var box = (ListBox)view.FindName("Tiles");
            var tile = (ListBoxItem)box.ItemContainerGenerator.ContainerFromIndex(0);
            var icon = (LauncherIcon)tile.Template.FindName("TileIcon",tile);
            Assert.Equal(36,icon.Width);
            var window = new AppearanceWindow(host) { ShowActivated=false,Opacity=0 };
            try
            {
                window.Show();
                ((ComboBox)window.FindName("IconBox")).SelectedItem=48;
                ((ComboBox)window.FindName("GapBox")).SelectedItem=8;
                ((ComboBox)window.FindName("ModeBox")).SelectedIndex=1;
                ((ComboBox)window.FindName("ColumnBox")).SelectedItem=520;
                ((ComboBox)window.FindName("ParagraphBox")).SelectedItem=12;
                ((ComboBox)window.FindName("PaperBox")).SelectedIndex=1;
                WpfStaHost.Pump();
                Assert.Equal(48,icon.Width);
                Assert.True(Theme.IsDark);
                Assert.Equal(36,host.Field<AppSettings>("_settings").Appearance.IconSize);
                if(apply) ((Button)window.FindName("SaveLook")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else window.Close();
                WpfStaHost.Pump();
                Assert.Equal(apply,Theme.IsDark);
                Assert.Same(icon,tile.Template.FindName("TileIcon",tile));
                Assert.Equal(apply ? 48 : 36,icon.Width);
                var saved=AppSettings.Load();
                Assert.Equal(apply ? 48 : 36,saved.Appearance.IconSize);
                Assert.Equal(apply ? "warm" : "theme",saved.Appearance.Paper);
            }
            finally {if(window.IsVisible) window.Close();}
        });
    }

    [Fact]
    public void PaperIsLocalToReadingModeAndResetOnExit()
    {
        using var sb = new SandboxScope();
        new AppSettings {FirstRunGuideShown = true, Appearance = new(){Paper="sage",ParagraphGap=12,ReadingWidth=520}}.Save();
        TestWindow.With((host,_) =>
        {
            host.Show(); host.SwitchMdCommand.Execute(null);
            var md = host.Field<MdToolView>("_mdView");
            var page = (ItemsControl)md.FindName("PreviewList");
            md.Call("ToggleReading");
            WpfStaHost.Pump();
            Assert.Equal(520,md.PreviewColumnMaxWidth);
            Assert.Equal(12,((Thickness)page.Resources["ReaderGap"]).Bottom);
            if(!SystemParameters.HighContrast)Assert.True(page.Resources.Contains("TextBody"));
            md.Call("ToggleReading");
            Assert.False(page.Resources.Contains("TextBody"));
            Assert.Equal(0,((Thickness)page.Resources["ReaderGap"]).Bottom);
        });
    }

    [Fact]
    public void LowPowerRemovesDecorativeShadowsIncludingOpenSettingsAndSkipsMotion()
    {
        using var sb = new SandboxScope();
        new AppSettings {FirstRunGuideShown = true}.Save();
        TestWindow.With((host,_) =>
        {
            host.Show();
            var toggle=(CheckBox)host.FindName("LowPowerToggle");
            var card=(Border)host.FindName("MoveCard");
            void Enable(bool set)
            {
                toggle.IsChecked=set;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
            }
            try
            {
                Enable(true);
                Assert.Null(card.Effect);
                Assert.False(Motion.Enabled);
                Assert.Null(Motion.CaptureRows((ListBox)host.FindName("ListItems")));
            }
            finally {Enable(false);}
            if(!SystemParameters.HighContrast)Assert.NotNull(card.Effect);
        });
    }

    [Theory]
    [InlineData(0,false,0)]
    [InlineData(500,false,720)]
    [InlineData(1000,false,1439)]
    [InlineData(517,true,745)]
    [InlineData(517,false,750)]
    public void TimeTrackSnapsAndClamps(int x,bool precise,int minutes) =>
        Assert.Equal(minutes,MainWindow.TimelineTimeAt(x,1000,precise).TotalMinutes);

    [Fact]
    public void TimelineMoveUsesDayHoverAndPreservesTheOriginalOnUndo()
    {
        using var sb = new SandboxScope();
        var due=DateTime.Today.AddHours(18).AddMinutes(35);
        new AppSettings {FirstRunGuideShown=true,TodoTimelineView=true}.Save();
        TodoStorage.Save([new() {Text="Meeting",DueAt=due,Remind=true}]);
        TestWindow.With((host,tasks)=>{
            host.Show();
            WpfStaHost.Pump();
            var week=(ItemsControl)host.FindName("TimelineDates");
            var day=(TimelineDate)week.Items[0];
            var target=(FrameworkElement)week.ItemContainerGenerator.ContainerFromIndex(0);
            host.Set("_dragOriginal",due);
            var candidate=host.ShowTimeTarget(target.TranslatePoint(new Point(10,10),host),false);
            Assert.Equal(day.Date + due.TimeOfDay,candidate);
            var newTime=due.Date.AddDays(3).AddHours(12);
            Assert.True(host.MoveScheduledTask(tasks[0],newTime));
            WpfStaHost.Pump();
            Assert.Equal(newTime,TodoStorage.Load().Single().DueAt);
            Assert.True(tasks[0].Item.Remind);
            ((Button)host.FindName("UndoTimeMove")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.Equal(due,TodoStorage.Load().Single().DueAt);
            tasks[0].IsDone=true;
            Assert.False(host.MoveScheduledTask(tasks[0],DateTime.Today));
        });
    }
}
