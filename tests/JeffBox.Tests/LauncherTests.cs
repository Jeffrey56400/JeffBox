using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;

namespace JeffBox.Tests;

public class LauncherTests
{
    sealed class LauncherTestScope : IDisposable
    {
        readonly SandboxScope _sandbox = new();
        public string DataDir => _sandbox.DataDir;
        public string PathInData(string rel) => _sandbox.PathInData(rel);

        public LauncherTestScope()
        {
            LauncherStorage.ResetForTests();
            IconExtract.ClearCache();
        }

        public void Dispose()
        {
            LauncherStorage.ResetForTests();
            IconExtract.ClearCache();
            _sandbox.Dispose();
        }
    }

    static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (captured != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
    }

    // ---------- LauncherStorage ----------

    [Fact]
    public void LauncherStorage_MissingFile_ReturnsDefaultCategoryWithoutError()
    {
        using var scope = new LauncherTestScope();

        var data = LauncherStorage.Load();

        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Single(data.Categories);
        Assert.Empty(data.Categories[0].Items);
        Assert.False(File.Exists(AppLog.LogPath));
    }

    [Fact]
    public void LauncherStorage_CorruptJson_BacksUpAndEntersReadOnlyProtection()
    {
        using var scope = new LauncherTestScope();
        var toolsPath = scope.PathInData("tools.json");
        const string corruptContent = "{ not valid json !!!";
        File.WriteAllText(toolsPath, corruptContent);

        var data = LauncherStorage.Load();

        Assert.True(LauncherStorage.LastLoadFailed);
        Assert.Single(data.Categories);
        var backups = Directory.GetFiles(scope.DataDir, "tools.json.corrupt-*");
        Assert.Single(backups);
        Assert.Equal(corruptContent, File.ReadAllText(backups[0]));

        // Read-only protection: Save / ScheduleSave / Flush must NOT overwrite corrupt file
        data.Categories[0].Items.Add(new LaunchItem { Name = "New", Path = "notepad" });
        LauncherStorage.ScheduleSave(data);
        LauncherStorage.Flush();
        LauncherStorage.Save(data);

        Assert.Equal(corruptContent, File.ReadAllText(toolsPath));
    }

    [Fact]
    public void LauncherStorage_EmptyFile_TreatedAsCorruptAndProtected()
    {
        using var scope = new LauncherTestScope();
        var toolsPath = scope.PathInData("tools.json");
        File.WriteAllText(toolsPath, "   \r\n");

        LauncherStorage.Load();

        Assert.True(LauncherStorage.LastLoadFailed);
        Assert.Single(Directory.GetFiles(scope.DataDir, "tools.json.corrupt-*"));
    }

    [Fact]
    public void LauncherStorage_LegacyFlatArrayAndBackwardCompat_LoadsSafely()
    {
        using var scope = new LauncherTestScope();
        var toolsPath = scope.PathInData("tools.json");

        // Legacy flat array
        File.WriteAllText(toolsPath, "[{\"Name\":\"NP\",\"Path\":\"notepad\"}]");
        var legacy = LauncherStorage.Load();
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Single(legacy.Categories);
        Assert.Single(legacy.Categories[0].Items);
        Assert.Equal("NP", legacy.Categories[0].Items[0].Name);
        Assert.Equal("", legacy.Categories[0].Items[0].Arguments);
        Assert.Equal("", legacy.Categories[0].Items[0].WorkingDir);

        // Pre-optimization JSON without Arguments / WorkingDir or with null fields
        File.WriteAllText(toolsPath,
            """{"Categories":[{"Id":"c1","Name":"Dev","Items":[{"Id":"i1","Name":"App","Path":"notepad","LaunchCount":5,"IconPath":null}]}],"SelectedCategory":"c1","SortByCount":true}""");
        var modern = LauncherStorage.Load();
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.True(modern.SortByCount);
        Assert.Equal("c1", modern.SelectedCategory);
        Assert.Equal("", modern.Categories[0].Items[0].Arguments);
        Assert.Equal("", modern.Categories[0].Items[0].WorkingDir);
        Assert.Equal("", modern.Categories[0].Items[0].IconPath);
    }

    [Fact]
    public void LauncherStorage_ScheduleSaveAndFlush_PersistsAndCancelPreventsWrite()
    {
        using var scope = new LauncherTestScope();
        var toolsPath = scope.PathInData("tools.json");
        var data = new LauncherData
        {
            SelectedCategory = "c1",
            SortByCount = false,
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "Tools",
                    Items =
                    [
                        new LaunchItem
                        {
                            Name = "Web",
                            Path = "https://example.com",
                            Arguments = "--app",
                            WorkingDir = @"C:\Windows",
                            LaunchCount = 3,
                        }
                    ]
                }
            ]
        };

        LauncherStorage.ScheduleSave(data);
        LauncherStorage.ScheduleSave(data);
        LauncherStorage.Flush();

        Assert.True(File.Exists(toolsPath));
        var reloaded = LauncherStorage.Load();
        Assert.Equal("https://example.com", reloaded.Categories[0].Items[0].Path);
        Assert.Equal("--app", reloaded.Categories[0].Items[0].Arguments);
        Assert.Equal(@"C:\Windows", reloaded.Categories[0].Items[0].WorkingDir);

        // CancelPendingSave discards queued write
        reloaded.Categories[0].Items.Clear();
        LauncherStorage.ScheduleSave(reloaded);
        LauncherStorage.CancelPendingSave();
        LauncherStorage.Flush();

        var afterCancel = LauncherStorage.Load();
        Assert.Single(afterCancel.Categories[0].Items);
    }

    // ---------- Pinyin & Fuzzy Search ----------

    [Theory]
    [InlineData("微信", "wx")]
    [InlineData("记事本", "jsb")]
    [InlineData("浏览器", "llq")]
    [InlineData("哔哩哔哩", "blbl")]
    [InlineData("任务管理器", "rwglq")]
    [InlineData("VS Code", "vscode")]
    [InlineData("微信WeChat", "wxwechat")]
    public void Pinyin_GetInitials_CoversGb2312Level1AndLevel2AndAscii(string input, string expected)
    {
        Assert.Equal(expected, Pinyin.GetInitials(input));
    }

    [Fact]
    public void Pinyin_ScoreItem_MatchesSubsequencePinyinAndMultiTerm()
    {
        Assert.NotNull(Pinyin.ScoreItem("wx", "微信", null, @"C:\a.exe"));
        Assert.NotNull(Pinyin.ScoreItem("llq", "浏览器", null, "https://example.com"));
        Assert.NotNull(Pinyin.ScoreItem("vsc", "VS Code", null, @"C:\vsc.exe"));
        Assert.NotNull(Pinyin.ScoreItem("gh", "代码", null, "https://github.com/org/repo"));
        Assert.NotNull(Pinyin.ScoreItem("wx ds", "微信读书", null, @"C:\wxds.exe"));
        Assert.Null(Pinyin.ScoreItem("wx", "记事本", null, @"C:\Windows\System32\text.exe"));

        var nameHit = Pinyin.ScoreItem("np", "Notepad", null, "https://example.com");
        var pathHit = Pinyin.ScoreItem("np", "Other", null, @"C:\notepad.exe");
        Assert.True(nameHit > pathHit);
    }

    // ---------- LauncherTarget ----------

    [Fact]
    public void LauncherTarget_ClassifiesUrlsProtocolsPathCommandsFilesAndDirs()
    {
        Assert.Equal(LaunchTargetKind.Empty, LauncherTarget.Classify("   ", out _, out _));
        Assert.Equal(LaunchTargetKind.WebUrl, LauncherTarget.Classify("https://example.com/a", out _, out _));
        Assert.Equal(LaunchTargetKind.WebUrl, LauncherTarget.Classify("http://localhost:8080", out _, out _));
        Assert.Equal(LaunchTargetKind.Protocol, LauncherTarget.Classify("ms-settings:", out _, out _));
        Assert.Equal(LaunchTargetKind.Protocol, LauncherTarget.Classify("ms-settings:display", out _, out _));
        Assert.Equal(LaunchTargetKind.Protocol, LauncherTarget.Classify("shell:AppsFolder", out _, out _));
        Assert.Equal(LaunchTargetKind.Directory, LauncherTarget.Classify(@"C:\Windows", out _, out _));
        Assert.Equal(LaunchTargetKind.File, LauncherTarget.Classify("\"C:\\Windows\\notepad.exe\"", out var unquoted, out _));
        Assert.Equal(@"C:\Windows\notepad.exe", unquoted);

        var cmdKind = LauncherTarget.Classify("notepad", out _, out var resolvedCmd);
        Assert.Equal(LaunchTargetKind.PathCommand, cmdKind);
        Assert.NotNull(resolvedCmd);
        Assert.True(File.Exists(resolvedCmd));

        Assert.Equal(LaunchTargetKind.Invalid, LauncherTarget.Classify("https://", out _, out _));
        Assert.Equal(LaunchTargetKind.Invalid, LauncherTarget.Classify("localhost:8080", out _, out _));
        Assert.Equal(LaunchTargetKind.Invalid, LauncherTarget.Classify("nonexistent_cmd_xyz_98765", out _, out _));

        Assert.Equal("github.com", LauncherTarget.SuggestName("https://github.com/trending"));
        Assert.Equal("ms-settings", LauncherTarget.SuggestName("ms-settings:"));
    }

    // ---------- IconExtract ----------

    [Fact]
    public void IconExtract_GetCustom_LimitsDecodePixelWidthTo64()
    {
        using var scope = new LauncherTestScope();
        var pngPath = scope.PathInData("large.png");

        RunOnSta(() =>
        {
            var wb = new WriteableBitmap(512, 512, 96, 96, PixelFormats.Bgra32, null);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(wb));
            using (var fs = File.Create(pngPath))
                enc.Save(fs);

            var bmp = IconExtract.GetCustomCached(pngPath);
            Assert.NotNull(bmp);
            Assert.Equal(64, bmp!.PixelWidth);
            Assert.True(bmp.IsFrozen);
        });
    }

    [Fact]
    public async Task IconExtract_LruCache_IsBoundedAndConcurrentSafe()
    {
        using var scope = new LauncherTestScope();

        RunOnSta(() =>
        {
            for (int i = 0; i < IconExtract.MaxCacheSize + 40; i++)
                IconExtract.GetCached($"nonexistent_{i}.txt", folder: false);

            Assert.True(IconExtract.CacheCount <= IconExtract.MaxCacheSize);
        });

        var tasks = Enumerable.Range(0, 12).Select(i =>
            IconExtract.GetTileIconAsync(i % 2 == 0 ? "https://example.com" : "notepad", "")).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, bmp =>
        {
            Assert.NotNull(bmp);
            Assert.True(bmp!.IsFrozen);
        });
    }

    [Fact]
    public async Task IconExtract_ConcurrentTileIcons_AllTargetsReturnFrozenIcons()
    {
        using var scope = new LauncherTestScope();

        var targets = new[]
        {
            "notepad",
            @"C:\Windows\System32\calc.exe",
            "https://www.bilibili.com",
            "ms-settings:display",
            @"C:\Windows",
        };
        var results = await Task.WhenAll(targets.Select(t => IconExtract.GetTileIconAsync(t, "")));
        Assert.All(results, bmp =>
        {
            Assert.NotNull(bmp);
            Assert.True(bmp!.IsFrozen);
        });
    }
}
