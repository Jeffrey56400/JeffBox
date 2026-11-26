using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;

namespace JeffBox.Tests;

public class Round3BaselineTests
{
    [Fact]
    public void AppSettings_NewRound3Fields_PreserveDefaultsOnOldJsonAndRoundtrip()
    {
        using var sb = new SandboxScope();

        var fresh = new AppSettings();
        Assert.Equal("all", fresh.TodoFilter);
        Assert.Equal("manual", fresh.TodoSort);
        Assert.False(fresh.TodoCalendarView);
        Assert.False(fresh.MdSplit);
        Assert.Equal(0.5, fresh.MdSplitRatio);
        Assert.False(fresh.MdPreviewMode);
        Assert.Equal("", fresh.MdSearchFolder);

        // 旧版 settings.json 不含第 3 轮新增的 7 个字段，源生成反序列化应保留全部缺省值
        var path = sb.PathInData("settings.json");
        File.WriteAllText(path, """
        {
          "Language": "en",
          "MinimizeToTray": false
        }
        """);

        var loaded = AppSettings.Load();
        Assert.Equal("en", loaded.Language);
        Assert.False(loaded.MinimizeToTray);
        Assert.Equal("all", loaded.TodoFilter);
        Assert.Equal("manual", loaded.TodoSort);
        Assert.False(loaded.TodoCalendarView);
        Assert.False(loaded.MdSplit);
        Assert.Equal(0.5, loaded.MdSplitRatio);
        Assert.False(loaded.MdPreviewMode);
        Assert.Equal("", loaded.MdSearchFolder);

        // 修改后保存并重新读取应完整保留
        loaded.TodoFilter = "today";
        loaded.TodoSort = "due";
        loaded.TodoCalendarView = true;
        loaded.MdSplit = true;
        loaded.MdSplitRatio = 0.62;
        loaded.MdPreviewMode = true;
        loaded.MdSearchFolder = @"C:\Notes";
        loaded.Save();

        var reloaded = AppSettings.Load();
        Assert.Equal("today", reloaded.TodoFilter);
        Assert.Equal("due", reloaded.TodoSort);
        Assert.True(reloaded.TodoCalendarView);
        Assert.True(reloaded.MdSplit);
        Assert.Equal(0.62, reloaded.MdSplitRatio, 4);
        Assert.True(reloaded.MdPreviewMode);
        Assert.Equal(@"C:\Notes", reloaded.MdSearchFolder);
    }

    [Fact]
    public void CorruptBackups_Backup_KeepsNewestKeepCopiesPerFile()
    {
        using var sb = new SandboxScope();
        var missing = sb.PathInData("missing.json");
        Assert.Null(CorruptBackups.Backup(missing));

        var todosPath = sb.PathInData("todos.json");
        var unrelatedBackup = sb.PathInData("tools.json.corrupt-20260101-000000");
        File.WriteAllText(unrelatedBackup, "keep-other-file");

        var created = new List<string>();
        for (var i = 1; i <= 7; i++)
        {
            File.WriteAllText(todosPath, $"corrupt-v{i}");
            var backup = CorruptBackups.Backup(todosPath, keep: 5);
            Assert.NotNull(backup);
            Assert.True(File.Exists(backup!));
            created.Add(backup);
        }

        var remaining = Directory.GetFiles(sb.DataDir, "todos.json.corrupt-*");
        Assert.Equal(5, remaining.Length);
        Assert.False(File.Exists(created[0]));
        Assert.False(File.Exists(created[1]));
        for (var i = 2; i < 7; i++)
        {
            Assert.True(File.Exists(created[i]));
            Assert.Equal($"corrupt-v{i + 1}", File.ReadAllText(created[i]));
        }

        // 不应误删同目录下其他文件的 .corrupt-* 备份
        Assert.True(File.Exists(unrelatedBackup));
    }

    [Fact]
    public void ThemeDialog_EnsureOwnerVisible_InvokedWhenMainWindowHiddenOrMinimized()
    {
        WpfStaHost.Run(() =>
        {
            var prevMain = Application.Current.MainWindow;
            var prevEnsure = ThemeDialog.EnsureOwnerVisible;
            var win = new Window
            {
                Width = 360,
                Height = 240,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Content = new Grid(),
            };
            Application.Current.MainWindow = win;
            try
            {
                var calls = 0;
                ThemeDialog.EnsureOwnerVisible = () => calls++;

                // 1) 主窗口未显示（IsVisible == false）时触发回调
                var t1 = ThemeDialog.AlertAsync("T1", "Hidden");
                WpfStaHost.Pump();
                Assert.Equal(1, calls);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.True(t1.IsCompletedSuccessfully);

                // 2) 主窗口最小化时触发回调
                win.Show();
                win.WindowState = WindowState.Minimized;
                var t2 = ThemeDialog.AlertAsync("T2", "Minimized");
                WpfStaHost.Pump();
                Assert.Equal(2, calls);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.True(t2.IsCompletedSuccessfully);

                // 3) 主窗口正常可见时不触发回调
                win.WindowState = WindowState.Normal;
                var t3 = ThemeDialog.AlertAsync("T3", "Visible");
                WpfStaHost.Pump();
                Assert.Equal(2, calls);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.True(t3.IsCompletedSuccessfully);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                ThemeDialog.EnsureOwnerVisible = prevEnsure;
                Application.Current.MainWindow = prevMain;
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }
}
