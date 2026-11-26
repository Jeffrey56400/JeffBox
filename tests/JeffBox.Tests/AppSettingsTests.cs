using System.Globalization;
using System.IO;
using TodoApp.Services;

namespace JeffBox.Tests;

public class AppSettingsTests
{
    [Fact]
    public void Load_WhenMissing_ReturnsDefaultsWithoutCrashLog()
    {
        using var sb = new SandboxScope();
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("zh-CN");
            var zhSettings = AppSettings.Load();
            Assert.True(zhSettings.MinimizeToTray);
            Assert.False(zhSettings.MdAssociate);
            Assert.Equal("zh", zhSettings.Language);
            Assert.Equal("light", zhSettings.Theme);
            Assert.True(double.IsNaN(zhSettings.WinX));
            Assert.False(File.Exists(AppLog.LogPath));

            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            var enSettings = AppSettings.Load();
            Assert.False(enSettings.MdAssociate);
            Assert.Equal("en", enSettings.Language);
            Assert.False(File.Exists(AppLog.LogPath));
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }

    [Fact]
    public void SaveAndLoad_PreservesNaNBoundsAndAllSettings()
    {
        using var sb = new SandboxScope();

        var s = new AppSettings
        {
            MinimizeToTray = false,
            Hotkey = "Ctrl+Alt+J",
            HotkeyMd = "Ctrl+Alt+M",
            Language = "en",
            Theme = "dark",
            RecentMd = @"C:\notes\a.md",
            RecentFiles = [@"C:\notes\a.md", @"C:\notes\b.md"],
            MdAssociate = false,
            WinX = double.NaN,
            WinY = 120.5,
            WinW = 900,
            WinH = 640,
            WinMax = true,
            LastTool = "md",
            AutoStart = true,
            OpenPosition = "near",
        };
        s.Save();

        var loaded = AppSettings.Load();
        Assert.False(loaded.MinimizeToTray);
        Assert.Equal("Ctrl+Alt+J", loaded.Hotkey);
        Assert.Equal("Ctrl+Alt+M", loaded.HotkeyMd);
        Assert.Equal("en", loaded.Language);
        Assert.Equal("dark", loaded.Theme);
        Assert.Equal(@"C:\notes\a.md", loaded.RecentMd);
        Assert.Equal(2, loaded.RecentFiles.Count);
        Assert.False(loaded.MdAssociate);
        Assert.True(double.IsNaN(loaded.WinX));
        Assert.Equal(120.5, loaded.WinY);
        Assert.Equal(900, loaded.WinW);
        Assert.Equal(640, loaded.WinH);
        Assert.True(loaded.WinMax);
        Assert.Equal("md", loaded.LastTool);
        Assert.True(loaded.AutoStart);
        Assert.Equal("near", loaded.OpenPosition);
    }

    [Fact]
    public void Load_WhenNullFieldsOrCorrupt_HandlesGracefully()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("settings.json");
        File.WriteAllText(path, """
        {
          "Language": null,
          "Theme": null,
          "RecentFiles": null,
          "Hotkey": null
        }
        """);

        var normalized = AppSettings.Load();
        Assert.Equal("zh", normalized.Language);
        Assert.Equal("light", normalized.Theme);
        Assert.NotNull(normalized.RecentFiles);
        Assert.Equal("", normalized.Hotkey);

        File.WriteAllText(path, "{ broken json");
        var fallback = AppSettings.Load();
        Assert.Equal("zh", fallback.Language);
        Assert.Single(Directory.GetFiles(sb.DataDir, "settings.json.corrupt-*"));
        Assert.True(File.Exists(AppLog.LogPath));
    }

    [Fact]
    public void Current_CachesPerDataDirAndReloadsWhenSandboxChanges()
    {
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("zh-CN");
            using var sb1 = new SandboxScope();
            var s1 = AppSettings.Current;
            s1.Language = "en";
            s1.Save();
            Assert.Same(s1, AppSettings.Current);

            using var sb2 = new SandboxScope();
            var s2 = AppSettings.Current;
            Assert.NotSame(s1, s2);
            Assert.Equal("zh", s2.Language);
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }
}
