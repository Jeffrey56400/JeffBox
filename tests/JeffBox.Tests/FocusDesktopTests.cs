using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class FocusDesktopTests
{
    [Fact]
    public void EmptyAgenda_OffersFreeFocusAndDoesNotInventATask()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w, all) =>
        {
            w.Show();
            WpfStaHost.Pump();
            Assert.True(Get<Border>(w,"FocusCard").IsVisible);
            Assert.False(Get<Button>(w,"FocusDoneBtn").IsVisible);
            Click(w,"FocusDetails");
            var clock = w.Field<FocusSession>("_focusClock");
            Assert.True(clock.Running);
            Assert.Null(clock.TaskId);
            Click(w,"StopFocusBtn");
            Assert.False(clock.Active);
            Assert.Empty(all);
        });
    }

    [Fact]
    public void CompactView_ShowsActiveTimerButReturnsToCompactWhenStopped()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, CompactTasks = true }.Save();
        TestWindow.With((w, _) =>
        {
            w.Show();
            WpfStaHost.Pump();
            var card = Get<Border>(w,"FocusCard");
            Assert.False(card.IsVisible);
            w.ToggleFocusTimer();
            Assert.True(card.IsVisible);
            w.StopFocusTimer();
            Assert.False(card.IsVisible);
        });
    }
    static T Get<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        Assert.IsAssignableFrom<T>(root.FindName(name));

    static void Click(FrameworkElement root, string name)
    {
        var button = Get<ButtonBase>(root, name);
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WpfStaHost.Pump();
    }

    [Fact]
    public void NextTask_PrefersDueChildAndSupportsCompletionUndoAcrossFocusBar()
    {
        using var sandbox = new SandboxScope();
        TodoStorage.Save([
            new TodoItem { Text = "future", Priority = 3, DueAt = DateTime.Today.AddDays(1) },
            new TodoItem { Text = "someday" },
            new TodoItem { Text = "parent", IsDone = true, Children =
                [new() { Text = "urgent child", DueAt = DateTime.Today.AddDays(-1) }] }
        ]);
        TestWindow.With((w, all) =>
        {
            w.Show();
            WpfStaHost.Pump();
            var next = Get<TextBlock>(w, "FocusTaskTitle");
            Assert.Equal("urgent child", next.Text);
            Click(w, "FocusDoneBtn");
            Assert.True(all[2].Children[0].IsDone);
            Assert.Equal("someday", next.Text);
            Click(w, "FocusMiniBtn");
            Assert.False(w.IsVisible);
            var bar = w.Field<Window>("_focusBar");
            Assert.True(bar.IsVisible);
            Assert.Equal("someday", Get<TextBlock>(bar, "TaskTitle").Text);
            Click(bar, "UndoBtn");
            Assert.False(all[2].Children[0].IsDone);
            Assert.Equal("urgent child", Get<TextBlock>(bar, "TaskTitle").Text);
            Click(bar, "ExpandBtn");
            Assert.True(w.IsVisible);
            Assert.False(bar.IsVisible);
        });
    }

    [Fact]
    public void FocusClock_PauseResumesWithoutResetAndCompletesOnlyOnceAfterSleep()
    {
        using var sandbox = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "writing" }]);
        TestWindow.With((w, all) =>
        {
            var start = DateTimeOffset.UtcNow;
            Click(w, "FocusTimerBtn");
            var timer = w.Field<object>("_focusClock");
            Assert.Equal(all[0].Id, timer.GetType().GetProperty("TaskId")!.GetValue(timer));
            timer.Call("Pause", start.AddMinutes(2));
            var paused = (TimeSpan)timer.Call("Remaining", start.AddMinutes(50))!;
            Assert.InRange(paused.TotalMinutes, 22.99, 23.2);
            timer.Call("Resume", start.AddMinutes(60));
            Assert.False((bool)timer.Call("Tick", start.AddMinutes(82))!);
            Assert.True((bool)timer.Call("Tick", start.AddMinutes(96))!);
            Assert.False((bool)timer.Call("Tick", start.AddMinutes(97))!);
            Assert.False(all[0].IsDone);
        });
    }

    [Fact]
    public void Activity_UsesActualTimestampsAndIsLazy()
    {
        using var sandbox = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text="untimed", IsDone=true, Children=[
             new() { Text="today", IsDone=true, CompletedAt=DateTime.Today },
             new() { Text="prior", IsDone=true, CompletedAt=DateTime.Today.AddYears(-1) },
             new() { Text="pending", IsDone=false, CompletedAt=DateTime.Today }
        ]}]);
        TestWindow.With((w, _) =>
        {
            w.Show();
            Click(w, "ActivityBtn");
            var history = w.Field<Window>("_activityWindow");
            Assert.Single(Get<ListBox>(history, "DayTasks").Items.Cast<object>());
            Assert.Contains("1", Get<TextBlock>(history, "YearSummary").Text);
            history.Close();
            Assert.Null(w.Field<Window?>("_activityWindow"));
        });
    }

    [Fact]
    public void LowPower_RestoresSolidSurfaceAndCompactHidesHero()
    {
        using var sandbox = new SandboxScope();
        new AppSettings {FirstRunGuideShown=true}.Save();
        Win11Backdrop.OsBuildOverride = () => 22631;
        Win11Backdrop.TransparencyEnabledOverride = () => true;
        try
        {
            TestWindow.With((w,_) =>
            {
                w.Call("ShowSettings");
                foreach(var key in new[]{"LowPowerToggle","CompactTasksToggle"})
                {
                    Get<ToggleButton>(w,key).IsChecked=true;
                    Click(w,key);
                }
                Assert.Equal(BackdropTier.Win11RoundSolid,w.ApplyWindowBackdrop());
                Assert.Equal(Visibility.Collapsed, Get<Border>(w,"FocusCard").Visibility);
            });
        }
        finally { Win11Backdrop.OsBuildOverride = null; Win11Backdrop.TransparencyEnabledOverride = null; }
    }
}
