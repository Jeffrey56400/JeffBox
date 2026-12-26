using System.IO;
using System.Security.Cryptography;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class UpdateShutdownTests
{
    static (string Current, VerifiedUpdate Update) PrepareFiles(SandboxScope sb)
    {
        string original = sb.PathInData("old.exe");
        string next = Path.Combine(sb.TempDir, "next.exe");
        File.WriteAllText(original, "old");
        byte[] data = "verified"u8.ToArray();
        File.WriteAllBytes(next, data);
        var asset = new ReleaseAsset("JeffBox.exe", Convert.ToHexString(SHA256.HashData(data)), data.Length);
        return (original, new VerifiedUpdate(next, asset, "1.4.0", "fixture"));
    }

    [Fact]
    public void PrepareLeavesTheExecutableInPlaceUntilAllExitHandlersComplete()
    {
        using var sb = new SandboxScope();
        var (path, update) = PrepareFiles(sb);
        bool started = false;
        using var pending = UpdateInstaller.Stage(path, update, exe =>
        {
            Assert.Equal("verified", File.ReadAllText(exe));
            started = true;
        });
        Assert.Equal("old", File.ReadAllText(path));
        Assert.False(started);
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.previous"));
        var backup = pending.Complete(0);
        Assert.True(started);
        Assert.Equal("old", File.ReadAllText(backup!));
        Assert.Throws<InvalidOperationException>(() => pending.Complete(0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AbortOrUnsuccessfulExitDiscardsOnlyStaging(bool abnormalExit)
    {
        using var sb = new SandboxScope();
        var (path, update) = PrepareFiles(sb);
        using (var pending = UpdateInstaller.Stage(path, update, _ => Assert.Fail("Aborted update launched")))
        {
            if (abnormalExit) Assert.Null(pending.Complete(1));
        }
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.previous"));
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal("verified", File.ReadAllText(update.Path));
    }

    [Fact]
    public void ChangedStagedBytesAbortBeforeRename()
    {
        using var sb = new SandboxScope();
        var (path, update) = PrepareFiles(sb);
        using (var pending = UpdateInstaller.Stage(path, update, _ => Assert.Fail("Changed update launched")))
        {
            string staged = Assert.Single(Directory.GetFiles(sb.DataDir, ".JeffBox-*.tmp"));
            File.WriteAllText(staged, "modified");
            Assert.Throws<InvalidDataException>(() => pending.Complete(0));
        }
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(sb.DataDir, "*.previous"));
        Assert.Equal("old", File.ReadAllText(path));
    }

    [Fact]
    public void FailedSaveOnTrayClose_ShowsTheWarningOnlyAfterWpfHasCancelledClosing()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, MinimizeToTray = false }.Save();
        TestWindow.With((window, _) =>
        {
            var settings = window.Field<AppSettings>("_settings");
            window.Show();
            WpfStaHost.Pump();
            window.Hide();
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            using (File.Open(sb.PathInData("settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                settings.WinW = 825;
                Assert.False(settings.TrySave().Success);
                window.Close();
                Assert.False(closed);
                Assert.False(ThemeDialog.IsOpen);
                WpfStaHost.Pump();
                Assert.True(ThemeDialog.IsOpen);
                Assert.True(window.IsVisible);
                Assert.True(ThemeDialog.TryHandleEscape());
            }
            Assert.True(window.TrySaveSession());
            window.Close();
            WpfStaHost.Pump();
            Assert.True(closed);
            Assert.False(settings.PendingSave);
        });
    }

    [Fact]
    public void CancelledCloseOffersAnotherSaveAndQuitWithoutLosingDraft()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true }.Save();
        TestWindow.With((window, _) =>
        {
            window.Show();
            var editor = (MdToolView)window.Call("EnsureMdView")!;
            var box = (System.Windows.Controls.TextBox)editor.FindName("Editor");
            box.Text = "before cancel";
            bool cancel = true;
            window.Closing += (_, e) => e.Cancel = cancel;
            Assert.False(window.TryHandleExternalQuitRequest(false));
            Assert.True(window.CanCapture);
            Assert.False(window.Field<bool>("_hwMonitorShutDown"));
            box.Text = "after cancel";
            cancel = false;
            Assert.True(window.TryHandleExternalQuitRequest(false));
            Assert.Equal("after cancel", MdDraftStore.TryLoad()?.Content);
        });
    }

    [Fact]
    public void IpcQuit_DoesNotWriteSettingsAgainAfterTheConfirmedSave()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true }.Save();
        TestWindow.With((window, _) =>
        {
            var settings = window.Field<AppSettings>("_settings");
            window.Show();
            WpfStaHost.Pump();
            bool closed = false;
            FileStream? duringClose = null;
            window.Closing += (_, _) => duringClose ??= File.Open(sb.PathInData("settings.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read);
            window.Closed += (_, _) => closed = true;
            try
            {
                Assert.True(window.TryHandleExternalQuitRequest(false));
                Assert.True(closed);
                Assert.False(settings.PendingSave);
                Assert.False(ThemeDialog.IsOpen);
            }
            finally { duringClose?.Dispose(); }
        });
    }
}
