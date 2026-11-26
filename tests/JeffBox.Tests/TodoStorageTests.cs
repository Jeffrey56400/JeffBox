using System.IO;
using System.Windows.Threading;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class TodoStorageTests
{
    [Fact]
    public void Load_WhenFileMissing_ReturnsEmptyWithoutErrorOrLog()
    {
        using var sb = new SandboxScope();

        var items = TodoStorage.Load();

        Assert.Empty(items);
        Assert.False(TodoStorage.LastLoadFailed);
        Assert.False(File.Exists(AppLog.LogPath));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsTreeAndMigratesLegacySubTasks()
    {
        using var sb = new SandboxScope();
        var id1 = Guid.NewGuid();
        var subId = Guid.NewGuid();
        var childId = Guid.NewGuid();

        var input = new List<TodoItem>
        {
            new()
            {
                Id = id1,
                Text = "Root Task",
                Details = "Markdown **details**",
                Priority = 3,
                IsDone = false,
                DueAt = new DateTime(2026, 12, 1, 9, 30, 0),
                Remind = true,
                Children =
                [
                    new TodoItem { Id = childId, Text = "Child Task", Priority = 1 }
                ],
                SubTasks =
                [
                    new SubTask { Id = subId, Text = "Legacy Sub", IsDone = true }
                ]
            }
        };

        TodoStorage.Save(input);
        var loaded = TodoStorage.Load();

        Assert.False(TodoStorage.LastLoadFailed);
        Assert.Single(loaded);
        var root = loaded[0];
        Assert.Equal(id1, root.Id);
        Assert.Equal("Root Task", root.Text);
        Assert.Equal("Markdown **details**", root.Details);
        Assert.Equal(3, root.Priority);
        Assert.True(root.Remind);
        Assert.Null(root.SubTasks);
        Assert.Equal(2, root.Children.Count);
        Assert.Equal(childId, root.Children[0].Id);
        Assert.Equal(subId, root.Children[1].Id);
        Assert.Equal("Legacy Sub", root.Children[1].Text);
        Assert.True(root.Children[1].IsDone);
    }

    [Fact]
    public void Load_ToleratesNullFieldsAndMissingProperties()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("todos.json");
        File.WriteAllText(path, """
        [
          null,
          {
            "Text": null,
            "Details": null,
            "Children": null,
            "SubTasks": null
          },
          {
            "Text": "Partial",
            "Children": [
              null,
              { "Text": "Nested", "Children": null }
            ],
            "SubTasks": [
              null,
              { "Text": null, "IsDone": true }
            ]
          }
        ]
        """);

        var items = TodoStorage.Load();

        Assert.False(TodoStorage.LastLoadFailed);
        Assert.Equal(2, items.Count);
        Assert.NotEqual(Guid.Empty, items[0].Id);
        Assert.Equal("", items[0].Text);
        Assert.Equal("", items[0].Details);
        Assert.NotNull(items[0].Children);
        Assert.Empty(items[0].Children);

        Assert.Equal("Partial", items[1].Text);
        Assert.Equal(2, items[1].Children.Count);
        Assert.Equal("Nested", items[1].Children[0].Text);
        Assert.NotNull(items[1].Children[0].Children);
        Assert.Equal("", items[1].Children[1].Text);
        Assert.True(items[1].Children[1].IsDone);
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.corrupt-*"));
    }

    [Fact]
    public async Task Load_RetriesTransientIoException_WithoutCorruptBackup()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep Me" }]);
        var path = sb.PathInData("todos.json");

        var locked = new ManualResetEventSlim(false);
        var blocker = Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            locked.Set();
            Thread.Sleep(110);
        });

        locked.Wait();
        var loaded = TodoStorage.Load();
        await blocker;

        Assert.False(TodoStorage.LastLoadFailed);
        Assert.Single(loaded);
        Assert.Equal("Keep Me", loaded[0].Text);
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.corrupt-*"));
    }

    [Fact]
    public void Load_WhenPersistentIoException_EntersReadOnlyWithoutCorruptBackup()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Protected" }]);
        var path = sb.PathInData("todos.json");

        using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var loaded = TodoStorage.Load();
            Assert.True(TodoStorage.LastLoadFailed);
            Assert.Empty(loaded);
            Assert.Empty(Directory.GetFiles(sb.DataDir, "*.corrupt-*"));

            // 只读保护：LastLoadFailed 为 true 时保存不生效
            TodoStorage.Save([new TodoItem { Text = "Should Not Overwrite" }]);
            TodoStorage.ScheduleSave(() => [new TodoItem { Text = "Should Not Overwrite" }]);
            TodoStorage.Flush();
        }

        Assert.True(File.Exists(AppLog.LogPath));
        // 锁释放后重新加载应仍能读出原数据
        var recovered = TodoStorage.Load();
        Assert.False(TodoStorage.LastLoadFailed);
        Assert.Single(recovered);
        Assert.Equal("Protected", recovered[0].Text);
    }

    [Fact]
    public void Load_WhenJsonCorrupt_CreatesCorruptBackupAndProtectsReadOnly()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("todos.json");
        const string corruptContent = "{ not valid json [";
        File.WriteAllText(path, corruptContent);

        var loaded = TodoStorage.Load();

        Assert.True(TodoStorage.LastLoadFailed);
        Assert.Empty(loaded);
        var backups = Directory.GetFiles(sb.DataDir, "todos.json.corrupt-*");
        Assert.Single(backups);
        Assert.Equal(corruptContent, File.ReadAllText(backups[0]));
        Assert.True(File.Exists(AppLog.LogPath));

        // 只读保护：Save / ScheduleSave / Flush 均不得覆盖坏文件
        TodoStorage.Save([new TodoItem { Text = "OverwriteAttempt" }]);
        TodoStorage.ScheduleSave(() => [new TodoItem { Text = "OverwriteAttempt2" }]);
        TodoStorage.Flush();

        Assert.Equal(corruptContent, File.ReadAllText(path));
    }

    [Fact]
    public async Task ScheduleSave_DebouncesRapidCallsAndSerializesToDisk()
    {
        using var sb = new SandboxScope();
        TodoStorage.DebounceMs = 280;
        var calls = 0;

        for (var i = 1; i <= 6; i++)
        {
            var idx = i;
            TodoStorage.ScheduleSave(() =>
            {
                Interlocked.Increment(ref calls);
                return [new TodoItem { Text = $"Item-{idx}" }];
            });
            await Task.Delay(35);
        }

        // 此时距最后一次调用仅约 35ms，防抖尚未触发
        Assert.Equal(0, Volatile.Read(ref calls));

        // 等待防抖到期并完成后台写盘
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && Volatile.Read(ref calls) == 0)
            await Task.Delay(40);
        TodoStorage.Flush();

        Assert.Equal(1, Volatile.Read(ref calls));
        var loaded = TodoStorage.Load();
        Assert.Single(loaded);
        Assert.Equal("Item-6", loaded[0].Text);
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.tmp"));
    }

    [Fact]
    public void ScheduleSave_FlushImmediatelyPersistsPendingSnapshot()
    {
        using var sb = new SandboxScope();
        TodoStorage.DebounceMs = 350;
        var snapshotCalls = 0;

        TodoStorage.ScheduleSave(() =>
        {
            Interlocked.Increment(ref snapshotCalls);
            return [new TodoItem { Text = "First" }];
        });
        TodoStorage.ScheduleSave(() =>
        {
            Interlocked.Increment(ref snapshotCalls);
            return [new TodoItem { Text = "Latest" }];
        });

        TodoStorage.Flush();

        Assert.Equal(1, snapshotCalls);
        var loaded = TodoStorage.Load();
        Assert.Single(loaded);
        Assert.Equal("Latest", loaded[0].Text);
    }

    [Fact]
    public void ScheduleSave_FromWpfDispatcherThread_FlushesCleanlyWithoutDeadlock()
    {
        using var sb = new SandboxScope();
        TodoStorage.DebounceMs = 150;
        Exception? threadEx = null;
        var done = new ManualResetEventSlim(false);

        var uiThread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                var frame = new DispatcherFrame();
                var capturedOnUi = false;

                TodoStorage.ScheduleSave(() =>
                {
                    capturedOnUi = Dispatcher.FromThread(Thread.CurrentThread) == dispatcher;
                    return [new TodoItem { Text = "FromDispatcher" }];
                });

                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) =>
                {
                    frame.Continue = false;
                }, dispatcher);
                timer.Start();
                Dispatcher.PushFrame(frame);

                TodoStorage.Flush();
                Assert.True(capturedOnUi);
                dispatcher.InvokeShutdown();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                done.Set();
            }
        });
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(threadEx);

        var loaded = TodoStorage.Load();
        Assert.Single(loaded);
        Assert.Equal("FromDispatcher", loaded[0].Text);
    }

    [Fact]
    public void Load_WithUtf8BomAndMissingFields_Succeeds()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("todos.json");
        AtomicFile.WriteAllText(path, "[{}]", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var loaded = TodoStorage.Load();
        Assert.False(TodoStorage.LastLoadFailed);
        Assert.Single(loaded);
        Assert.NotEqual(Guid.Empty, loaded[0].Id);
        Assert.Equal("", loaded[0].Text);
        Assert.NotNull(loaded[0].Children);
    }

    [Fact]
    public async Task ScheduleSave_AndSave_AreSafeUnderConcurrentCallers()
    {
        using var sb = new SandboxScope();
        TodoStorage.DebounceMs = 30;

        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 15; i++)
            {
                var w = worker;
                var step = i;
                TodoStorage.ScheduleSave(() => [new TodoItem { Text = $"W{w}-{step}" }]);
                if (i % 5 == 0)
                    TodoStorage.Save([new TodoItem { Text = $"Sync-{w}-{step}" }]);
                Thread.Sleep(5);
            }
        })).ToArray();

        await Task.WhenAll(tasks);
        TodoStorage.Flush();

        var loaded = TodoStorage.Load();
        Assert.False(TodoStorage.LastLoadFailed);
        Assert.Single(loaded);
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.tmp"));
    }

    [Fact]
    public async Task CancelPendingSave_DropsQueuedDebounceWithoutWriting()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Restored" }]);
        TodoStorage.DebounceMs = 150;
        var called = 0;

        TodoStorage.ScheduleSave(() =>
        {
            Interlocked.Increment(ref called);
            return [new TodoItem { Text = "StaleOldData" }];
        });
        TodoStorage.CancelPendingSave();

        await Task.Delay(260);
        TodoStorage.Flush();

        Assert.Equal(0, called);
        var loaded = TodoStorage.Load();
        Assert.Single(loaded);
        Assert.Equal("Restored", loaded[0].Text);
    }
}
