using System.IO;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class V14LifetimeTests
{
    sealed class ManualClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
        internal ManualTimer? Timer { get; private set; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => Timer = new ManualTimer(callback, state);
    }

    sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        public TimeSpan Delay { get; private set; }
        public bool Stopped { get; private set; }
        public bool Change(TimeSpan dueTime, TimeSpan period) { Delay = dueTime; return true; }
        public void Tick() { if (!Stopped) callback(state); }
        public void Dispose() => Stopped = true;
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }

    [Fact]
    public void DailyScheduler_HandlesFirstSaveResumeAndCrossDayChangesInOneSession()
    {
        using var sb = new SandboxScope();
        var clock = new ManualClock();
        using var scheduler = new DailyBackupScheduler(clock);
        var timer = clock.Timer!;
        Assert.Equal(TimeSpan.FromSeconds(10), timer.Delay);
        timer.Tick();
        Assert.Empty(DataBackup.ListAutoBackups());
        TodoStorage.Save([new TodoItem { Text = "day 1" }]);
        Assert.Equal(TimeSpan.FromSeconds(10), timer.Delay);
        timer.Tick();
        Assert.Single(DataBackup.ListAutoBackups());
        clock.Now = clock.Now.AddDays(1);
        scheduler.Resume();
        Assert.Equal(TimeSpan.FromSeconds(2), timer.Delay);
        timer.Tick();
        Assert.Single(DataBackup.ListAutoBackups());
        TodoStorage.Save([new TodoItem { Text = "day 2" }]);
        File.SetLastWriteTimeUtc(sb.PathInData("todos.json"), DateTime.UtcNow.AddMinutes(2));
        Assert.Equal(TimeSpan.FromSeconds(10), timer.Delay);
        timer.Tick();
        Assert.Equal(2, DataBackup.ListAutoBackups().Count);
        timer.Tick();
        Assert.Equal(2, DataBackup.ListAutoBackups().Count);
        clock.Now = clock.Now.AddDays(1);
        TodoStorage.Save([new TodoItem { Text = "day 3" }]);
        File.SetLastWriteTimeUtc(sb.PathInData("todos.json"), DateTime.UtcNow.AddMinutes(4));
        timer.Tick();
        Assert.Equal(3, DataBackup.ListAutoBackups().Count);
        scheduler.Dispose();
        Assert.True(timer.Stopped);
    }

    [Fact]
    public void FailedSave_RetriesWithoutAnAdditionalEdit()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "before" }]);
        var paths = new LauncherData { Categories = [new() { Name = "before" }] };
        LauncherStorage.Save(paths);
        using (File.Open(sb.PathInData("todos.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (File.Open(sb.PathInData("tools.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            TodoStorage.Save([new TodoItem { Text = "after" }]);
            paths.Categories[0].Name = "after";
            LauncherStorage.Save(paths);
            Assert.True(TodoStorage.HasPendingChanges);
            Assert.True(LauncherStorage.HasPendingChanges);
        }
        Assert.True(SpinWait.SpinUntil(() => !TodoStorage.HasPendingChanges && !LauncherStorage.HasPendingChanges, 8000));
        Assert.Equal("after", TodoStorage.Load().Single().Text);
        Assert.Equal("after", LauncherStorage.Load().Categories.Single().Name);
    }

    [Fact]
    public void FailedCapture_IsRetriedOnTheOwningDispatcher()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            int called = 0;
            TodoStorage.ScheduleSave(() =>
            {
                if (called++ == 0) throw new IOException("capture failure");
                return [new TodoItem { Text = "after" }];
            });
            Assert.False(TodoStorage.TryFlush().Success);
            Assert.True(TodoStorage.TryFlush().Success);
            Assert.Equal("after", TodoStorage.Load().Single().Text);
        });
    }

    [Fact]
    public void StorageFailure_DuringDraftFlush_PreventsIpcExit()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w, _) =>
        {
            var md = (MdToolView)w.Call("EnsureMdView")!;
            var editor = (System.Windows.Controls.TextBox)md.FindName("Editor");
            editor.Text = "before";
            md.FlushDraft();
            editor.Text = "after";
            using (File.Open(Path.Combine(MdDraftStore.DraftDir, "draft.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(w.TryHandleExternalQuitRequest(false));
                Assert.True(md.DraftPending);
                Assert.False(w.Field<bool>("_mdCloseConfirmed"));
            }
            Assert.True(w.TrySaveSession());
            Assert.Equal("after", MdDraftStore.TryLoad()?.Content);
        });
    }

    [Fact]
    public void QuitSignal_DoesNotClaimExitWhenReceiverKeepsMutex()
    {
        using var sb = new SandboxScope();
        var suffix = ".test." + Guid.NewGuid().ToString("N");
        var name = @"Local\JeffBox.Tests" + suffix;
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var received = new ManualResetEventSlim();
        using var server = SingleInstanceIpc.StartServer(suffix, _ => { });
        server.QuitRequested += () => received.Set();
        var owner = new Thread(() =>
        {
            using var mutex = new Mutex(true, name);
            ready.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            mutex.ReleaseMutex();
        });
        owner.Start();
        try
        {
            Assert.True(ready.Wait(3000));
            Assert.Equal(App.QuitResult.Timeout, App.RequestQuit(name, suffix, 350));
            Assert.True(received.Wait(1500));
            Assert.True(owner.IsAlive);
        }
        finally { release.Set(); owner.Join(); }
        Assert.Equal(App.QuitResult.NotRunning, App.RequestQuit(name, suffix, 350));
    }

    [Fact]
    public void TrashExpiration_RequiresAValidIndexAndKeepsLiveAttachments()
    {
        using var sb = new SandboxScope();
        var task = new TodoItem { Text = "file" };
        var img = Attachments.AddCopyBytes(task.Id, [4], ".png")!;
        TodoStorage.Save([task]);
        TodoStorage.Load();
        var now = DateTime.UtcNow;
        var entry = TodoTrash.Stage(task, null, 0, null, now, 7);
        Assert.Single(TodoTrash.Read(now.AddDays(6)));
        Assert.Empty(TodoTrash.Read(now.AddDays(8)));
        Assert.NotNull(Attachments.GetPath(task.Id, img));
        Assert.False(Directory.Exists(sb.PathInData(Path.Combine("trash", entry.Key.ToString("N")))));
    }
}
