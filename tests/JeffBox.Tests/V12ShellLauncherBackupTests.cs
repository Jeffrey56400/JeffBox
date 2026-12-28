using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;

namespace JeffBox.Tests;

public class V12ShellLauncherBackupTests
{
    static string FindRepoRoot()
    {
        var cur = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(cur))
        {
            if (File.Exists(Path.Combine(cur, "TodoApp.csproj")))
                return cur;
            cur = Path.GetDirectoryName(cur);
        }
        throw new InvalidOperationException("Could not locate repository root containing TodoApp.csproj.");
    }

    // ---------- 1. REL-04, REL-01, REL-05, REL-07: Manifest, Metadata, publish.ps1 & JeffBox.iss ----------

    [Fact]
    public void ReleaseMetadata_Manifest_Csproj_PublishScript_AndInnoSetup_MatchRuntime()
    {
        var repoRoot = FindRepoRoot();

        // 1) The assembly, file and product versions represent the same release.
        var version = App.ProductVersion;
        var fileVersion = version + ".0";
        var assembly = typeof(App).Assembly;
        Assert.Equal(fileVersion, assembly.GetName().Version?.ToString());
        Assert.Equal(fileVersion, assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version);
        Assert.Equal(version, assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]);

        // 2) app.manifest declares PerMonitorV2, longPathAware, and Win10/11 supportedOS
        var manifestPath = Path.Combine(repoRoot, "app.manifest");
        Assert.True(File.Exists(manifestPath), "app.manifest must exist");
        var manifest = File.ReadAllText(manifestPath);
        var identity = System.Xml.Linq.XDocument.Parse(manifest).Root!
            .Element("{urn:schemas-microsoft-com:asm.v1}assemblyIdentity");
        Assert.Equal(fileVersion, identity?.Attribute("version")?.Value);
        Assert.Contains("<dpiAwareness", manifest);
        Assert.Contains("PerMonitorV2,PerMonitor", manifest);
        Assert.Contains("<longPathAware", manifest);
        Assert.Contains(">true</longPathAware>", manifest);
        Assert.Contains("{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}", manifest);

        // 3) TodoApp.csproj references app.manifest and sets metadata
        var csproj = File.ReadAllText(Path.Combine(repoRoot, "TodoApp.csproj"));
        Assert.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", csproj);
        Assert.Contains($"<Version>{version}</Version>", csproj);
        Assert.Contains("<Company>", csproj);
        Assert.Contains("<Copyright>", csproj);
        Assert.Contains("<Description>", csproj);

        // 4) installer/JeffBox.iss checks
        var iss = File.ReadAllText(Path.Combine(repoRoot, "installer", "JeffBox.iss"));
        Assert.Contains($"#define MyAppVersion \"{version}\"", iss);
        Assert.Contains("AppVersion={#MyAppVersion}", iss);
        Assert.Contains("VersionInfoVersion={#MyAppVersion}.0", iss);
        Assert.Contains("OutputBaseFilename=JeffBox-Setup-{#MyAppVersion}", iss);
        Assert.Contains("AppMutex=Local\\JeffBox.SingleInstance", iss);
        Assert.Contains("ArchitecturesAllowed=x64compatible", iss);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64compatible", iss);
        Assert.DoesNotContain("GetEnv('ProgramFiles')", iss);
        Assert.Contains("--quit", iss);
        Assert.Contains("PrepareToInstall", iss);
        Assert.Contains("CurUninstallStepChanged", iss);

        // 5) scripts/publish.ps1 has repo root guard and -RefreshRepoArtifacts switch
        var ps1Path = Path.Combine(repoRoot, "scripts", "publish.ps1");
        var ps1 = File.ReadAllText(ps1Path);
        Assert.Contains("[switch]$RefreshRepoArtifacts", ps1);
        Assert.Contains("Refusing to write directly to repository root", ps1);
    }

    // ---------- 2. REL-02: SingleInstanceIpc QUIT & --quit CLI ----------

    [Fact]
    public async Task SingleInstanceIpc_QuitCommand_RaisesQuitRequestedWithoutWaking()
    {
        using var sb = new SandboxScope();
        var suffix = ".v12quit." + Guid.NewGuid().ToString("N")[..8];
        int wakes = 0;
        var quitTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = SingleInstanceIpc.StartServer(suffix, _ => Interlocked.Increment(ref wakes));
        server.QuitRequested += () => quitTcs.TrySetResult();

        Assert.True(SingleInstanceIpc.SendQuitToRunningInstance(suffix, timeoutMs: 2000));
        await quitTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, wakes);
    }

    [Fact]
    public async Task App_ParseStartupArgs_And_QuitRunningInstanceIfPresent_WorkCleanly()
    {
        var opts = App.ParseStartupArgs(["--quit"]);
        Assert.True(opts.Quit);
        Assert.False(opts.Unregister);
        Assert.False(opts.StartMinimized);

        using var sb = new SandboxScope();
        var suffix = ".v12mutex." + Guid.NewGuid().ToString("N")[..8];
        var mutexName = @"Local\JeffBox.TestQuit" + suffix;

        // No running instance -> returns false immediately
        Assert.False(App.QuitRunningInstanceIfPresent(mutexName, suffix, waitExitMs: 500));

        // Active instance holding mutex on another thread -> receives QUIT and releases mutex
        var ownerReady = new ManualResetEventSlim(false);
        var releaseSignal = new ManualResetEventSlim(false);
        var ownerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = SingleInstanceIpc.StartServer(suffix, _ => { });
        server.QuitRequested += () => releaseSignal.Set();

        var ownerThread = new Thread(() =>
        {
            using var m = new Mutex(true, mutexName, out bool created);
            if (created)
            {
                ownerReady.Set();
                releaseSignal.Wait(3000);
                m.ReleaseMutex();
            }
            ownerDone.TrySetResult();
        })
        { IsBackground = true };
        ownerThread.Start();
        Assert.True(ownerReady.Wait(2000));

        Assert.True(App.QuitRunningInstanceIfPresent(mutexName, suffix, waitExitMs: 3000));
        await ownerDone.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // ---------- 3. REL-03: First-startup AutoStart sync from HKCU Run ----------

    [Fact]
    public void SystemIntegration_And_AppSettings_SyncAutoStartFromRegistryOnFreshInstall()
    {
        const string exePath = @"C:\Users\me\AppData\Local\Programs\JeffBox\JeffBox.exe";
        Assert.True(SystemIntegration.IsRunValuePointingToExe($"\"{exePath}\" --minimized", exePath));
        Assert.True(SystemIntegration.IsRunValuePointingToExe($"\"{exePath.ToLowerInvariant()}\" --minimized", exePath));
        Assert.False(SystemIntegration.IsRunValuePointingToExe(@"""D:\Other\JeffBox.exe"" --minimized", exePath));
        Assert.False(SystemIntegration.IsRunValuePointingToExe(null, exePath));

        var tempRegPath = @"Software\JeffBoxTests_" + Guid.NewGuid().ToString("N");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(tempRegPath);
            using (var runKey = root.CreateSubKey(SystemIntegration.RunKeyPath))
                runKey.SetValue(SystemIntegration.RunValueName, $"\"{exePath}\" --minimized");

            // Sandbox mode skips registry sync
            var sandboxDefaults = AppSettings.CreateFreshInstallDefaults(exePath, isSandbox: true, root: root);
            Assert.False(sandboxDefaults.AutoStart);

            // Real first-startup syncs AutoStart = true when Run\JeffBox matches current executable
            var freshDefaults = AppSettings.CreateFreshInstallDefaults(exePath, isSandbox: false, root: root);
            Assert.True(freshDefaults.AutoStart);

            // Mismatched executable path leaves AutoStart = false
            var otherDefaults = AppSettings.CreateFreshInstallDefaults(@"D:\Other\JeffBox.exe", isSandbox: false, root: root);
            Assert.False(otherDefaults.AutoStart);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(tempRegPath, throwOnMissingSubKey: false);
        }
    }

    // ---------- 4. BUG-H02: TodoJsonContext MaxDepth=256 & SaveFailed on serialization errors ----------

    [Fact]
    public void TodoStorage_SupportsDeepSubtaskTrees_AndRaisesSaveFailedWhenSerializationFails()
    {
        using var sb = new SandboxScope();

        // 45-level subtask tree (90+ JSON depth > default 64) saves and loads without failure
        var root45 = BuildNestedTodo(45);
        int failCount = 0;
        void OnFail(Exception _) => Interlocked.Increment(ref failCount);
        TodoStorage.SaveFailed += OnFail;
        try
        {
            TodoStorage.Save([root45]);
            Assert.Equal(0, Volatile.Read(ref failCount));

            var loaded = TodoStorage.Load();
            Assert.Single(loaded);
            Assert.Equal(45, MeasureDepth(loaded[0]));

            // Over MaxDepth=256 (~140 levels -> JSON depth > 256) in Save() must not crash and must raise SaveFailed
            TodoStorage.ResetForTests();
            var overDeep = BuildNestedTodo(140);
            TodoStorage.Save([overDeep]);
            Assert.Equal(1, Volatile.Read(ref failCount));

            // Flush() with throwing snapshot raises SaveFailed
            TodoStorage.ResetForTests();
            TodoStorage.ScheduleSave(() => [BuildNestedTodo(140)]);
            TodoStorage.Flush();
            Assert.Equal(2, Volatile.Read(ref failCount));
        }
        finally
        {
            TodoStorage.SaveFailed -= OnFail;
        }

        static TodoItem BuildNestedTodo(int depth)
        {
            var cur = new TodoItem { Text = $"Level-{depth}" };
            for (int d = depth - 1; d >= 1; d--)
                cur = new TodoItem { Text = $"Level-{d}", Children = [cur] };
            return cur;
        }

        static int MeasureDepth(TodoItem item) =>
            item.Children.Count == 0 ? 1 : 1 + item.Children.Max(MeasureDepth);
    }

    // ---------- 5. BUG-H03: LauncherJsonContext comments/trailing commas & ValidateToolsEntry ----------

    [Fact]
    public void LauncherStorage_And_DataBackup_AcceptCommentsTrailingCommas_AndRejectMalformedToolsJson()
    {
        using var sb = new SandboxScope();
        var commentedTools = """
            // Hand-edited launcher config
            {
              "Categories": [
                {
                  "Name": "Dev",
                  "Items": [
                    { "Name": "Notepad", "Path": "notepad", "LaunchCount": 3, },
                  ],
                },
              ],
              "SortByCount": true,
            }
            """;
        File.WriteAllText(sb.PathInData("tools.json"), commentedTools);
        var loaded = LauncherStorage.Load();
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Equal("Dev", loaded.Categories[0].Name);
        Assert.Equal(3, loaded.Categories[0].Items[0].LaunchCount);

        // Good archive with comments & trailing commas passes ValidateBackup
        var goodZip = Path.Combine(sb.TempDir, "good-tools.zip");
        WriteZip(goodZip, ("tools.json", commentedTools));
        Assert.True(DataBackup.ValidateBackup(goodZip).IsValid);

        // Malformed typed fields must be rejected by ValidateBackup before Restore
        string[] invalidPayloads =
        [
            """{"Categories":[{"Items":[{"Name":"Bad","Path":"notepad","LaunchCount":"abc"}]}]}""",
            """{"Categories":[],"SortByCount":"yes"}""",
            """{"categories":"not-an-array"}""",
            """[123]""",
        ];
        for (int i = 0; i < invalidPayloads.Length; i++)
        {
            var badZip = Path.Combine(sb.TempDir, $"bad-tools-{i}.zip");
            WriteZip(badZip, ("tools.json", invalidPayloads[i]));
            var res = DataBackup.ValidateBackup(badZip);
            Assert.False(res.IsValid);
            Assert.Equal("tools.json", res.InvalidEntry);
        }
    }

    // ---------- 6. BUG-M10: ChipBtn alignment & ChipBg != HoverBg ----------

    [Fact]
    public void ChipBtn_HonorsHorizontalContentAlignment_AndDistinguishesChipBgFromHoverBg()
    {
        Assert.NotEqual(Theme.Color("ChipBg", Theme.Light), Theme.Color("HoverBg", Theme.Light));
        Assert.NotEqual(Theme.Color("ChipBg", Theme.Dark), Theme.Color("HoverBg", Theme.Dark));

        WpfStaHost.Run(() =>
        {
            var win = new Window { Width = 320, Height = 180, ShowActivated = false };
            var stack = new StackPanel();
            var style = (Style)Application.Current.FindResource("ChipBtn");

            var defaultChip = new Button { Style = style, Content = "Centered", Width = 200 };
            var leftChip = new Button
            {
                Style = style,
                Content = "Left Tree Item",
                Width = 200,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            stack.Children.Add(defaultChip);
            stack.Children.Add(leftChip);
            win.Content = stack;
            win.Show();
            WpfStaHost.Pump();

            try
            {
                Assert.Equal(HorizontalAlignment.Center, defaultChip.HorizontalContentAlignment);
                var cpDefault = FindVisualChild<ContentPresenter>(defaultChip);
                var cpLeft = FindVisualChild<ContentPresenter>(leftChip);
                Assert.NotNull(cpDefault);
                Assert.NotNull(cpLeft);
                Assert.Equal(HorizontalAlignment.Center, cpDefault!.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Left, cpLeft!.HorizontalAlignment);
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    // ---------- 7. BUG-M11b & BUG-M22: LauncherTarget env vars & dotted directory names ----------

    [Fact]
    public void LauncherTarget_ExpandsEnvVarsInDrivePaths_AndPreservesDottedDirectoryNames()
    {
        using var sb = new SandboxScope();
        var verDir = Directory.CreateDirectory(Path.Combine(sb.TempDir, "v1.1.0")).FullName;
        var dotDir = Directory.CreateDirectory(Path.Combine(sb.TempDir, ".vscode")).FullName;
        var exeFile = Path.Combine(verDir, "JeffBox.Client.exe");
        File.WriteAllText(exeFile, "stub");

        const string envName = "JEFFBOX_V12_TARGET_DIR";
        Environment.SetEnvironmentVariable(envName, verDir);
        try
        {
            // Drive path containing %ENV% must reach ExpandEnvironmentVariables (not short-circuited by Uri.IsFile)
            var envFileTarget = $@"%{envName}%\JeffBox.Client.exe";
            Assert.Equal(LaunchTargetKind.File, LauncherTarget.Classify(envFileTarget, out _, out var resolved1));
            Assert.Equal(exeFile, resolved1);

            // Even with explicit drive prefix + %ENV% segment in the middle
            var rootDrive = Path.GetPathRoot(verDir)!.TrimEnd('\\');
            var rest = verDir[(rootDrive.Length + 1)..];
            Environment.SetEnvironmentVariable("JEFFBOX_V12_SUBPATH", rest);
            var midEnvTarget = $@"{rootDrive}\%JEFFBOX_V12_SUBPATH%\JeffBox.Client.exe";
            Assert.Equal(LaunchTargetKind.File, LauncherTarget.Classify(midEnvTarget, out _, out var resolved2));
            Assert.Equal(exeFile, resolved2);

            // file:/// URI with %ENV% also expands
            var fileUriTarget = "file:///" + midEnvTarget.Replace('\\', '/');
            Assert.Equal(LaunchTargetKind.File, LauncherTarget.Classify(fileUriTarget, out _, out var resolved3));
            Assert.Equal(exeFile, resolved3);

            // SuggestName preserves .ext on directories and dotfiles
            Assert.Equal("v1.1.0", LauncherTarget.SuggestName(verDir));
            Assert.Equal(".vscode", LauncherTarget.SuggestName(dotDir));
            Assert.Equal("JeffBox.Client", LauncherTarget.SuggestName(exeFile));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
            Environment.SetEnvironmentVariable("JEFFBOX_V12_SUBPATH", null);
        }
    }

    // ---------- 8. BUG-M13b: SuppressSaveForRestore ----------

    [Fact]
    public void Storage_SuppressSaveForRestore_PreventsStaleInMemoryWritesAcrossAllThreeStores()
    {
        using var sb = new SandboxScope();

        TodoStorage.Save([new TodoItem { Text = "Restored Todo" }]);
        LauncherStorage.Save(new LauncherData { Categories = [new LaunchCategory { Name = "Restored Cat" }] });
        new AppSettings { Language = "en", Theme = "dark" }.Save();

        TodoStorage.SuppressSaveForRestore = true;
        LauncherStorage.SuppressSaveForRestore = true;
        AppSettings.SuppressSaveForRestore = true;

        TodoStorage.Save([new TodoItem { Text = "Stale Todo" }]);
        TodoStorage.ScheduleSave(() => [new TodoItem { Text = "Stale Scheduled Todo" }]);
        TodoStorage.Flush();

        LauncherStorage.Save(new LauncherData { Categories = [new LaunchCategory { Name = "Stale Cat" }] });
        LauncherStorage.ScheduleSave(new LauncherData { Categories = [new LaunchCategory { Name = "Stale Scheduled Cat" }] });
        LauncherStorage.Flush();

        new AppSettings { Language = "zh", Theme = "light" }.Save();

        Assert.Equal("Restored Todo", TodoStorage.Load()[0].Text);
        Assert.Equal("Restored Cat", LauncherStorage.Load().Categories[0].Name);
        Assert.Equal("en", AppSettings.Load().Language);
    }

    // ---------- 9. BUG-M23: IconExtract custom icon env vars & LastWriteTimeUtc cache invalidation ----------

    [Fact]
    public async Task IconExtract_ExpandsEnvVars_AndInvalidatesCustomIconCacheOnFileModification()
    {
        using var sb = new SandboxScope();
        IconExtract.ResetForTests();

        // 1x1 red PNG vs 2x2 blue PNG
        byte[] png1x1 = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
        byte[] png2x2 = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAADklEQVR4nGNgYPjPwAAABAYB8X+p5mEAAAAASUVORK5CYII=");

        var iconFile = Path.Combine(sb.TempDir, "custom-icon.png");
        File.WriteAllBytes(iconFile, png1x1);
        File.SetLastWriteTimeUtc(iconFile, new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc));

        const string envVar = "JEFFBOX_V12_ICON_DIR";
        Environment.SetEnvironmentVariable(envVar, sb.TempDir);
        try
        {
            var envIconPath = $@"%{envVar}%\custom-icon.png";
            var first = await IconExtract.GetCustomAsync(envIconPath);
            Assert.NotNull(first);
            Assert.True(IconExtract.TryGetCustomCached(envIconPath, out var cachedFirst));
            Assert.Same(first, cachedFirst);

            // Overwrite file on disk with a newer timestamp -> cache must miss old entry and reload
            File.WriteAllBytes(iconFile, png2x2);
            File.SetLastWriteTimeUtc(iconFile, new DateTime(2026, 12, 11, 9, 30, 0, DateTimeKind.Utc));

            Assert.False(IconExtract.TryGetCustomCached(envIconPath, out _));
            var second = await IconExtract.GetCustomAsync(envIconPath);
            Assert.NotNull(second);
            Assert.NotSame(first, second);

            // GetByExtension uses SHGFI_USEFILEATTRIBUTES directly and returns a frozen icon
            var extIcon = IconExtract.GetByExtension(".txt");
            Assert.NotNull(extIcon);
            Assert.True(extIcon!.IsFrozen);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVar, null);
            IconExtract.ResetForTests();
        }
    }

    // ---------- 10. BUG-M24: UpdateChecker SemVer 2.0 & HotkeyInfo normalization ----------

    [Theory]
    [InlineData("1.1.0-beta.2", "1.1.0-beta.10", true)]
    [InlineData("1.1.0-beta.10", "1.1.0-beta.2", false)]
    [InlineData("1.1.0-alpha", "1.1.0-alpha.1", true)]
    [InlineData("1.1.0-1", "1.1.0-beta", true)]
    [InlineData("1.1.0-rc.1", "1.1.0-", false)] // Trailing empty '-' rejected
    [InlineData("1.1.0-", "1.1.0-rc.1", false)] // Invalid currentVersion rejected
    public void UpdateChecker_SemVer2PreRelease_AndEmptyDashValidation(string current, string latest, bool expectedNewer)
    {
        Assert.Equal(expectedNewer, UpdateChecker.IsNewerVersion(current, latest));
    }

    [Fact]
    public async Task PreviousRelease_CanFindCurrentInstallerAndFastPackage()
    {
        var version = App.ProductVersion;
        var setup = $"JeffBox-Setup-{version}.exe";
        var digest = new string('a', 64);
        using var client = new HttpClient(new DelegateHandler(request =>
        {
            Assert.Equal($"JeffBox/{version}", request.Headers.UserAgent.ToString());
            Assert.Equal(UpdateChecker.LatestReleaseApiUrl, request.RequestUri?.AbsoluteUri);
            var feed = new
            {
                tag_name = $"v{version}",
                assets = new[] { setup, "JeffBox-SelfContainedFast.exe", "JeffBox-SelfContainedFast.zip" }
                    .Select(name => new { name, size = 100000, digest = $"sha256:{digest}" })
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(feed))
            };
        }));

        var result = await UpdateChecker.CheckLatestAsync("1.4.0", httpClient: client);
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal(version, result.LatestVersion);
        Assert.Equal($"{UpdateChecker.ReleasesPageUrl}/tag/v{version}", result.ReleaseUrl);
        Assert.Contains(result.Assets, a => a.Name == UpdateInstaller.AssetName(version, "SelfContainedFast", true));
        Assert.Contains(result.Assets, a => a.Name == UpdateInstaller.AssetName(version, "SelfContainedFast", false));
        Assert.Contains(result.Assets, a => a.Name == "JeffBox-SelfContainedFast.zip");
    }

    [Theory]
    [InlineData("1.4.0")]
    [InlineData(null)]
    public async Task LocalRelease_DoesNotOfferAnOlderOrIdenticalBuild(string? publishedVersion)
    {
        var version = publishedVersion ?? App.ProductVersion;
        using var client = new HttpClient(new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"tag_name\":\"v{version}\"}}")
        }));
        var result = await UpdateChecker.CheckLatestAsync(App.ProductVersion, httpClient: client);
        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal(version, result.LatestVersion);
    }

    [Fact]
    public async Task UpdateChecker_CheckLatestAsync_FailsWhenCurrentVersionInvalid()
    {
        using var sb = new SandboxScope();
        var called = false;
        using var client = new HttpClient(new DelegateHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v1.4.0"}"""),
            };
        }));

        var res = await UpdateChecker.CheckLatestAsync("not-a-semver", CancellationToken.None, client);
        Assert.Equal(UpdateStatus.Failed, res.Status);
        Assert.False(called);
    }

    [Fact]
    public void HotkeyInfo_MapsOemPipe_SupportsEscape_AndNormalizesBeforeReservedAndConflictLookup()
    {
        var prevLang = Loc.Lang;
        try
        {
            Loc.Init("en");

            // Key.OemPipe <-> "\"
            var formatted = HotkeyInfo.Format(ModifierKeys.Control | ModifierKeys.Alt, Key.OemPipe);
            Assert.Equal(@"Ctrl+Alt+\", formatted);
            Assert.True(HotkeyInfo.TryParse(@"Ctrl+Alt+\", out var mods, out var vk));
            Assert.Equal(HotkeyInfo.MOD_CONTROL | HotkeyInfo.MOD_ALT, mods);
            Assert.Equal((uint)KeyInterop.VirtualKeyFromKey(Key.OemPipe), vk);

            // Esc / Escape recognized and normalized before Reserved table lookup
            Assert.True(HotkeyInfo.TryParse("Ctrl+Shift+Escape", out _, out var escVk));
            Assert.Equal((uint)KeyInterop.VirtualKeyFromKey(Key.Escape), escVk);

            var v1 = HotkeyInfo.Validate("Ctrl+Alt+Delete");
            Assert.False(v1.Ok);
            Assert.Contains("reserved", v1.Reason!, StringComparison.OrdinalIgnoreCase);

            var v2 = HotkeyInfo.Validate("Shift + Ctrl + Escape");
            Assert.False(v2.Ok);
            Assert.Contains("Task Manager", v2.Reason!, StringComparison.OrdinalIgnoreCase);

            var v3 = HotkeyInfo.Validate("alt+f4");
            Assert.False(v3.Ok);
            Assert.Contains("close window", v3.Reason!, StringComparison.OrdinalIgnoreCase);

            // ConflictHint normalizes modifier order before Knowledge lookup
            var hint = HotkeyInfo.ConflictHint("alt + ctrl + a");
            Assert.Contains("QQ", hint);
        }
        finally
        {
            Loc.Init(prevLang);
        }
    }

    // ---------- 11. v1.2 Upgrade: AlwaysOnTop & Follow System Theme ----------

    [Fact]
    public void AppSettings_And_Theme_SupportAlwaysOnTop_AndFollowSystemTheme()
    {
        using var sb = new SandboxScope();
        var s = new AppSettings
        {
            AlwaysOnTop = true,
            Theme = "System",
        };
        s.Save();

        var loaded = AppSettings.Load();
        Assert.True(loaded.AlwaysOnTop);
        Assert.Equal(Theme.System, loaded.Theme);

        WpfStaHost.Run(() =>
        {
            var prevMode = Theme.RequestedMode;
            var prevOverride = Theme.SystemUsesDarkOverride;
            try
            {
                bool systemDark = true;
                Theme.SystemUsesDarkOverride = () => systemDark;

                int changedEvents = 0;
                void OnThemeChanged(string _) => changedEvents++;
                Theme.Changed += OnThemeChanged;
                try
                {
                    Theme.Apply(Theme.System);
                    Assert.Equal(Theme.System, Theme.RequestedMode);
                    Assert.True(Theme.IsSystemMode);
                    Assert.Equal(Theme.Dark, Theme.Current);
                    Assert.True(Theme.IsDark);

                    // Same system state -> RefreshSystemThemeIfNeeded is a no-op
                    changedEvents = 0;
                    Assert.False(Theme.RefreshSystemThemeIfNeeded());
                    Assert.Equal(0, changedEvents);

                    // Windows flips to Light -> RefreshSystemThemeIfNeeded switches seamlessly
                    systemDark = false;
                    Assert.True(Theme.RefreshSystemThemeIfNeeded());
                    Assert.Equal(Theme.Light, Theme.Current);
                    Assert.False(Theme.IsDark);
                    Assert.Equal(1, changedEvents);

                    // Explicit Dark mode ignores RefreshSystemThemeIfNeeded
                    Theme.Apply(Theme.Dark);
                    Assert.False(Theme.IsSystemMode);
                    Assert.False(Theme.RefreshSystemThemeIfNeeded());
                    Assert.Equal(Theme.Dark, Theme.Current);
                }
                finally
                {
                    Theme.Changed -= OnThemeChanged;
                }
            }
            finally
            {
                Theme.SystemUsesDarkOverride = prevOverride;
                Theme.Apply(prevMode);
            }
        });
    }

    // ---------- 12. v1.2 Upgrade: Silent Daily Rolling Auto-Backup ----------

    [Fact]
    public void DataBackup_SilentDailyAutoBackup_ExcludesBackupsDir_CreatesOncePerModifiedDay_AndPrunesBeyondRetainCount()
    {
        using var sb = new SandboxScope();
        var todosPath = sb.PathInData("todos.json");
        TodoStorage.Save([new TodoItem { Text = "Day 1 Todo" }]);

        var baseDay = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Local);
        var baseUtc = new DateTime(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(todosPath, baseUtc);

        // Day 1: creates backups/auto-20261201.zip
        Assert.True(DataBackup.TryCreateDailyAutoBackup(retainCount: 3, baseDay, out var day1Zip));
        Assert.NotNull(day1Zip);
        Assert.Equal("auto-20261201.zip", Path.GetFileName(day1Zip!));
        Assert.True(File.Exists(day1Zip));
        Assert.True(DataBackup.ValidateBackup(day1Zip).IsValid);

        // Same day again (even if todos modified) -> skipped (once per day)
        TodoStorage.Save([new TodoItem { Text = "Day 1 Later" }]);
        File.SetLastWriteTimeUtc(todosPath, baseUtc.AddHours(2));
        Assert.False(DataBackup.TryCreateDailyAutoBackup(retainCount: 3, baseDay.AddHours(3), out _));

        // Sync day1Zip timestamp after Day 1 test setup so Day 2 tests "no modification since latest auto-backup"
        File.SetLastWriteTimeUtc(day1Zip, baseUtc.AddHours(3));

        // Day 2 WITHOUT any file modification since day1Zip -> skipped
        Assert.False(DataBackup.TryCreateDailyAutoBackup(retainCount: 3, baseDay.AddDays(1), out _));

        // Days 2..5 WITH modifications -> creates auto-20261202..20261205 and prunes older beyond retainCount=3
        for (int d = 1; d <= 4; d++)
        {
            TodoStorage.Save([new TodoItem { Text = $"Day {d + 1} Todo" }]);
            var writeTime = baseUtc.AddDays(d);
            File.SetLastWriteTimeUtc(todosPath, writeTime);
            Assert.True(DataBackup.TryCreateDailyAutoBackup(retainCount: 3, baseDay.AddDays(d), out var zipPath));
            File.SetLastWriteTimeUtc(zipPath!, writeTime.AddSeconds(5));
        }

        var remaining = DataBackup.ListAutoBackups().Select(Path.GetFileName).ToList();
        Assert.Equal(["auto-20261205.zip", "auto-20261204.zip", "auto-20261203.zip"], remaining);

        // Export excludes backups/ to prevent recursive zip growth
        var manualExport = Path.Combine(sb.TempDir, "manual.zip");
        DataBackup.Export(manualExport);
        using (var zr = ZipFile.OpenRead(manualExport))
        {
            Assert.DoesNotContain(zr.Entries,
                e => e.FullName.Replace('\\', '/').StartsWith("backups/", StringComparison.OrdinalIgnoreCase));
        }

        // Restoring an auto-backup recovers data while keeping backups/ history intact
        var restoreTarget = Path.Combine(DataBackup.AutoBackupsDir, "auto-20261204.zip");
        DataBackup.Restore(restoreTarget);
        Assert.Equal("Day 4 Todo", TodoStorage.Load()[0].Text);
        Assert.Equal(3, DataBackup.ListAutoBackups().Count);
    }

    // ---------- 13. v1.2 Upgrade: Launcher Power Actions (Run as Admin, Open File Location, Alt+1..9, Drop Folder) ----------

    [Fact]
    public void LaunchToolView_PowerActions_RunAsAdmin_OpenLocation_AltQuickLaunch_AndDropDottedDir()
    {
        using var sb = new SandboxScope();
        var dottedDir = Directory.CreateDirectory(Path.Combine(sb.TempDir, "release-v1.2.0")).FullName;
        var localBat = Path.Combine(dottedDir, "deploy.cmd");
        File.WriteAllText(localBat, "@echo off");

        var data = new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Name = "Main",
                    Items =
                    [
                        new LaunchItem { Name = "DeployScript", Path = localBat, Arguments = "--prod" },
                        new LaunchItem { Name = "ReleaseFolder", Path = dottedDir },
                        new LaunchItem { Name = "DocsSite", Path = "https://github.com/Jeffrey56400/JeffBox" },
                    ],
                },
            ],
        };
        LauncherStorage.Save(data);

        var started = new List<ProcessStartInfo>();
        LaunchToolView.StartProcessForTests = psi => started.Add(psi);
        try
        {
            WpfStaHost.Run(() =>
            {
                var win = new Window { Width = 640, Height = 520, ShowActivated = false };
                var view = new LaunchToolView();
                win.Content = view;
                win.Show();
                WpfStaHost.Pump();

                try
                {
                    // 1) Capabilities check: file/cmd supports RunAsAdmin + OpenLocation; folder only OpenLocation; URL neither
                    Assert.Equal((true, true), LaunchToolView.GetTilePowerCapabilities(localBat));
                    Assert.Equal((false, true), LaunchToolView.GetTilePowerCapabilities(dottedDir));
                    Assert.Equal((false, false), LaunchToolView.GetTilePowerCapabilities("https://github.com"));

                    // 2) Alt+1..9 quick launch: Alt+2 launches 2nd visible tile (ReleaseFolder), Alt+9 out-of-range is safely consumed
                    Assert.True(view.TryHandleLauncherShortcut(Key.D2, ModifierKeys.Alt));
                    WpfStaHost.Pump();
                    Assert.Single(started);
                    Assert.Equal(dottedDir, started[0].FileName);
                    Assert.Equal("", started[0].Verb);

                    Assert.True(view.TryHandleLauncherShortcut(Key.D9, ModifierKeys.Alt));
                    WpfStaHost.Pump();
                    Assert.Single(started);

                    // 3) Select 1st tile (DeployScript) and press Ctrl+Shift+Enter -> Verb = "runas"
                    var tilesList = (ListBox)view.FindName("Tiles");
                    tilesList.SelectedIndex = 0;
                    Assert.True(view.TryHandleLauncherShortcut(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift));
                    WpfStaHost.Pump();
                    Assert.Equal(2, started.Count);
                    Assert.Equal(localBat, started[1].FileName);
                    Assert.Equal("runas", started[1].Verb);
                    Assert.Equal("--prod", started[1].Arguments);
                    Assert.True(started[1].UseShellExecute);

                    // 4) Select 3rd tile (Web URL) and press Ctrl+Shift+Enter -> does not launch with runas
                    tilesList.SelectedIndex = 2;
                    Assert.True(view.TryHandleLauncherShortcut(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift));
                    WpfStaHost.Pump();
                    Assert.Equal(2, started.Count);

                    // 5) OpenFileLocationAsync builds explorer.exe /select,"<path>"
                    var fileTile = (LaunchToolView.TileVm)tilesList.Items[0]!;
                    Assert.True(view.OpenFileLocationAsync(fileTile).GetAwaiter().GetResult());
                    Assert.Equal(3, started.Count);
                    Assert.Equal("explorer.exe", started[2].FileName);
                    Assert.Equal($"/select,\"{Path.GetFullPath(localBat)}\"", started[2].Arguments);

                    // 6) AddDroppedFiles preserves dotted directory names (e.g. .vscode / v1.2.0)
                    var dotVscode = Directory.CreateDirectory(Path.Combine(sb.TempDir, ".vscode")).FullName;
                    var addDropped = typeof(LaunchToolView).GetMethod("AddDroppedFiles", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var curCatField = typeof(LaunchToolView).GetField("_curCat", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var curCat = (LaunchCategory)curCatField.GetValue(view)!;
                    addDropped.Invoke(view, [new[] { dotVscode }, curCat]);
                    Assert.Contains(curCat.Items, i => i.Name == ".vscode" && i.Path == dotVscode);
                }
                finally
                {
                    win.Close();
                    WpfStaHost.Pump();
                }
            });
        }
        finally
        {
            LaunchToolView.StartProcessForTests = null;
        }
    }

    // ---------- Helpers ----------

    static void WriteZip(string zipPath, params (string Name, string Content)[] entries)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var z = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var e = z.CreateEntry(name);
            using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
            sw.Write(content);
        }
    }

    static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var ch = VisualTreeHelper.GetChild(root, i);
            if (ch is T match) return match;
            var nested = FindVisualChild<T>(ch);
            if (nested != null) return nested;
        }
        return null;
    }

    sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }
}
