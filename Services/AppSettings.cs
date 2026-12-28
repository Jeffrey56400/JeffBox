using System.Globalization;
using System.IO;
using System.Text.Json;

namespace TodoApp.Services;

/// <summary>应用设置，保存在 %APPDATA%\JeffBox\settings.json</summary>
public class AppSettings
{
    const int SaveFailedNotifyThrottleMs = 30_000;

    /// <summary>点关闭时是最小化到托盘（true）还是直接退出（false）</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>全局快捷键（显示/隐藏窗口），空串表示停用</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+T";

    /// <summary>直达各工具页的快捷键，空串表示停用</summary>
    public string HotkeyTodo { get; set; } = "";
    public string HotkeyMd { get; set; } = "";
    public string HotkeyLaunch { get; set; } = "";
    public string HotkeySearch { get; set; } = "";
    public string HotkeyCapture { get; set; } = "Ctrl+Alt+J";

    /// <summary>独立硬件监控悬浮窗全局开关快捷键，空串表示停用</summary>
    public string HotkeyHwMonitor { get; set; } = "";

    /// <summary>界面语言：zh / en</summary>
    public string Language { get; set; } = "zh";

    /// <summary>主题：light / dark / system</summary>
    public string Theme { get; set; } = Services.Theme.Light;

    /// <summary>强调色预设：blue / system / emerald / violet / amber</summary>
    public string AccentColor { get; set; } = Services.Theme.AccentBlue;
    public bool LowPowerMode { get; set; }
    public bool CompactGlobalSearch { get; set; } = true;
    public List<SmartList> SmartLists { get; set; } = [];
    public AppearancePreferences Appearance { get; set; } = new();
    public bool CompactTasks { get; set; }
    public int FocusMinutes { get; set; } = 25;
    public WorkHours PlanningHours { get; set; } = new();
    public bool FocusLogEnabled { get; set; }
    public ToolPreferences Toolbox { get; set; } = new();
    public bool FocusBarPinned { get; set; } = true;

    /// <summary>启动器视图模式：grid / list</summary>
    public string LauncherViewMode { get; set; } = "grid";
    public string LauncherLayout { get; set; } = "tabs";
    internal const string DefaultDockMode = "smart";
    public string LauncherDockMode { get; set; } = DefaultDockMode;
    public bool RecentLaunchesEnabled { get; set; } = true;
    public List<LaunchVisit> LaunchVisits { get; set; } = [];
    public List<ProjectPlace> ProjectPlaces { get; set; } = [];
    public bool ProjectCollapsed { get; set; }

    /// <summary>窗口始终置顶（Pin / Always on Top）</summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>MD 工具上次编辑的文件</summary>
    public string RecentMd { get; set; } = "";

    /// <summary>MD 最近打开的文件（新的在前，上限 10 由写入方维护）</summary>
    public List<string> RecentFiles { get; set; } = new();

    /// <summary>双击 .md 用工具箱打开（文件关联）</summary>
    public bool MdAssociate { get; set; } = true;

    /// <summary>窗口位置与尺寸（关闭时记住）</summary>
    public double WinX { get; set; } = double.NaN;
    public double WinY { get; set; } = double.NaN;
    public double WinW { get; set; } = double.NaN;
    public double WinH { get; set; } = double.NaN;
    public bool WinMax { get; set; }

    /// <summary>上次打开的工具页：todo / md / launch</summary>
    public string LastTool { get; set; } = "todo";

    /// <summary>开机自启动</summary>
    public bool AutoStart { get; set; }
    public bool RegisterOpenWith { get; set; } = true;

    public bool AutoCheckUpdates { get; set; }
    public bool UseUpdateMirrors { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>启动 / 快捷方式呼出时窗口出现的位置：remember(默认) / screen(鼠标屏居中) / near(鼠标附近)</summary>
    public string OpenPosition { get; set; } = "remember";

    /// <summary>启动器打开快捷方式后自动隐藏窗口</summary>
    public bool HideAfterLaunch { get; set; } = true;

    /// <summary>待办筛选：all / today / upcoming / overdue / done</summary>
    public string TodoFilter { get; set; } = "all";

    /// <summary>待办排序：manual / due / created</summary>
    public string TodoSort { get; set; } = "manual";

    /// <summary>待办是否显示日历面板</summary>
    public bool TodoCalendarView { get; set; }
    public bool CalendarDueOnly { get; set; }
    public bool CalendarClean { get; set; }
    public bool TodoTimelineView { get; set; }

    public int TrashRetentionDays { get; set; } = 7;

    /// <summary>MD 工具分屏实时预览开关</summary>
    public bool MdSplit { get; set; }

    /// <summary>MD 工具分屏比例（0..1）</summary>
    public double MdSplitRatio { get; set; } = 0.5;

    /// <summary>MD 工具是否处于预览模式</summary>
    public bool MdPreviewMode { get; set; }

    /// <summary>MD 全文检索上次选择的文件夹</summary>
    public string MdSearchFolder { get; set; } = "";

    /// <summary>是否已展示过首次启动功能引导</summary>
    public bool FirstRunGuideShown { get; set; }

    /// <summary>独立硬件监控悬浮窗开关</summary>
    public bool HwMonitorEnabled { get; set; }

    /// <summary>硬件监控悬浮窗目标显示器设备名（空串表示主显示器自动，或如 \\.\DISPLAY2）</summary>
    public string HwMonitorDevice { get; set; } = "";

    /// <summary>硬件监控悬浮窗停靠位置：top-left / top-center / top-right / bottom-left / bottom-center / bottom-right / custom</summary>
    public string HwMonitorAnchor { get; set; } = "top-right";

    /// <summary>硬件监控悬浮窗 X 轴像素偏移（-4000..4000）</summary>
    public int HwMonitorOffsetX { get; set; } = 16;

    /// <summary>硬件监控悬浮窗 Y 轴像素偏移（-4000..4000）</summary>
    public int HwMonitorOffsetY { get; set; } = 16;

    /// <summary>硬件监控悬浮窗背景透明度（0.0..0.95）</summary>
    public double HwMonitorOpacity { get; set; } = 0.72;

    /// <summary>硬件监控悬浮窗布局样式：horizontal / vertical</summary>
    public string HwMonitorLayout { get; set; } = "horizontal";

    /// <summary>硬件监控采样刷新间隔（毫秒，500..10000）</summary>
    public int HwMonitorIntervalMs { get; set; } = 1500;

    /// <summary>硬件监控悬浮窗字体大小（9..22pt，默认 12）</summary>
    public double HwMonitorFontSize { get; set; } = 12.0;

    /// <summary>硬件监控悬浮窗各指标显示开关（至少保留 1 项可见）</summary>
    public bool HwMonitorShowCpu { get; set; } = true;
    public bool HwMonitorShowGpu { get; set; } = true;
    public bool HwMonitorShowRam { get; set; } = true;
    public bool HwMonitorShowVram { get; set; } = true;
    public bool HwMonitorShowNet { get; set; } = true;
    public bool HwMonitorShowDisk { get; set; } = true;
    public bool HwMonitorShowTrends { get; set; }

    static string Dir => AppPaths.DataDir;
    static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly object SyncLock = new();
    static AppSettings? _current;
    static string? _currentDir;
    static int _lastLoadFailed;
    static int _suppressSaveForRestore;

    /// <summary>是否处于「上次加载失败」状态：为 true 时进入只读保护，禁止覆盖原 settings.json，直到用户确认重置</summary>
    public static bool LastLoadFailed
    {
        get => Volatile.Read(ref _lastLoadFailed) != 0;
        private set => Volatile.Write(ref _lastLoadFailed, value ? 1 : 0);
    }

    /// <summary>备份恢复期间抑制旧内存设置写回磁盘，防止覆盖刚恢复的 settings.json</summary>
    public static bool SuppressSaveForRestore
    {
        get => Volatile.Read(ref _suppressSaveForRestore) != 0;
        set => Volatile.Write(ref _suppressSaveForRestore, value ? 1 : 0);
    }

    /// <summary>最近一次因 JSON 损坏产生的 .corrupt 备份路径</summary>
    public static string? LastLoadBackupPath { get; private set; }

    static long _lastSaveFailedNotifyTickMs;

    /// <summary>
    /// settings.json 写盘失败通知：同一次故障期间 30 秒内最多触发一次。
    /// 可能在任意调用线程触发，订阅者须自行调度回 UI 线程；订阅者自身的异常会被捕获记录，不影响写盘流程。
    /// </summary>
    public static event Action<Exception>? SaveFailed;

    static void RaiseSaveFailed(Exception ex)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastSaveFailedNotifyTickMs);
        if (last != 0 && now - last < SaveFailedNotifyThrottleMs) return;
        Interlocked.Exchange(ref _lastSaveFailedNotifyTickMs, now);

        var handler = SaveFailed;
        if (handler == null) return;
        foreach (Delegate d in handler.GetInvocationList())
        {
            try { ((Action<Exception>)d)(ex); }
            catch (Exception hookEx) { AppLog.Warn("AppSettings.SaveFailed", "SaveFailed 订阅者抛出异常", hookEx); }
        }
    }

    /// <summary>进程内共享设置实例（首次访问按当前 DataDir 加载一次，之后返回同一实例）</summary>
    public static AppSettings Current
    {
        get
        {
            var dir = Dir;
            if (_current != null && string.Equals(_currentDir, dir, StringComparison.OrdinalIgnoreCase))
                return _current;

            lock (SyncLock)
            {
                dir = Dir;
                if (_current != null && string.Equals(_currentDir, dir, StringComparison.OrdinalIgnoreCase))
                    return _current;
                _currentDir = dir;
                return _current = LoadCore();
            }
        }
    }

    public static AppSettings Load()
    {
        lock (SyncLock)
            return LoadCore();
    }

    internal static string DetectSystemLanguage(CultureInfo? uiCulture = null)
    {
        var culture = uiCulture ?? CultureInfo.CurrentUICulture;
        return culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
    }

    internal static AppSettings CreateFreshInstallDefaults(
        string? exePath = null,
        bool? isSandbox = null,
        Microsoft.Win32.RegistryKey? root = null) => new()
    {
        MdAssociate = false,
        Language = DetectSystemLanguage(),
        AutoStart = SystemIntegration.IsAutoStartRegistered(exePath, isSandbox, root),
    };

    static AppSettings LoadCore()
    {
        LastLoadFailed = false;
        LastLoadBackupPath = null;
        var path = FilePath;
        if (!File.Exists(path))
            return CreateFreshInstallDefaults();

        string json;
        try
        {
            json = AtomicFile.ReadAllTextWithRetry(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return CreateFreshInstallDefaults();
        }
        catch (Exception ex)
        {
            LastLoadFailed = true;
            AppLog.Error("AppSettings.Load", ex, $"Failed to read {path}");
            return new AppSettings { MdAssociate = false };
        }

        try
        {
            var settings = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings)
                           ?? throw new JsonException("settings.json deserialized to null");
            Normalize(settings);
            return settings;
        }
        catch (Exception ex)
        {
            LastLoadFailed = true;
            BackupCorruptSettings(path, ex);
            return new AppSettings { MdAssociate = false };
        }
    }

    static void BackupCorruptSettings(string path, Exception ex)
    {
        var backup = CorruptBackups.Backup(path);
        LastLoadBackupPath = backup;
        AppLog.Error("AppSettings.Load", ex,
            backup != null ? $"Corrupt settings.json backed up to {backup}" : $"Corrupt settings.json at {path}");
    }

    internal static void Normalize(AppSettings s)
    {
        s.Hotkey ??= "";
        s.HotkeyTodo ??= "";
        s.HotkeyMd ??= "";
        s.HotkeyLaunch ??= "";
        s.HotkeySearch = s.HotkeySearch?.Trim() ?? "";
        s.HotkeyCapture = s.HotkeyCapture?.Trim() ?? "";
        if (new[] { s.Hotkey, s.HotkeyTodo, s.HotkeyMd, s.HotkeyLaunch, s.HotkeySearch, s.HotkeyHwMonitor }
            .Any(h => string.Equals(h?.Trim(), s.HotkeyCapture, StringComparison.OrdinalIgnoreCase)))
            s.HotkeyCapture = "";
        s.HotkeyHwMonitor = string.IsNullOrWhiteSpace(s.HotkeyHwMonitor) ? "" : s.HotkeyHwMonitor.Trim();
        // Language/Theme 归一到合法常量：界面语言判断与设置页单选都用精确等值比较，
        // "zh-CN"/"en-US"/"Dark" 之类的手写值不归一会让两组单选全部落空
        s.Language = string.IsNullOrWhiteSpace(s.Language)
            ? "zh"
            : s.Language.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";
        var rawTheme = s.Theme?.Trim();
        s.Theme = string.IsNullOrEmpty(rawTheme)
            ? Services.Theme.Light
            : rawTheme.Equals(Services.Theme.Dark, StringComparison.OrdinalIgnoreCase)
                ? Services.Theme.Dark
                : rawTheme.Equals(Services.Theme.System, StringComparison.OrdinalIgnoreCase)
                    ? Services.Theme.System
                    : Services.Theme.Light;
        s.AccentColor = NormalizeAccentColor(s.AccentColor);
        s.FocusMinutes = Math.Clamp(s.FocusMinutes, 1, 120);
        if (s.PlanningHours is not { Valid: true }) s.PlanningHours = new();
        s.LauncherViewMode = NormalizeLauncherViewMode(s.LauncherViewMode);
        s.LauncherLayout = NormalizeLauncherLayout(s.LauncherLayout);
        s.LauncherDockMode = NormalizeDockMode(s.LauncherDockMode);
        if (s.TodoCalendarView) s.TodoTimelineView = false;
        LaunchHistory.Normalize(s);
        s.SmartLists = SmartList.Normalize(s.SmartLists);
        s.Toolbox = new ToolPreferences
        {
            CardLimit=Math.Clamp(s.Toolbox?.CardLimit??0,0,500),
            PersonalSearch=s.Toolbox?.PersonalSearch==true,
            KeepOperations=s.Toolbox?.KeepOperations==true,
            Density=s.Toolbox?.Density is "compact" or "roomy" ? s.Toolbox.Density : "auto",
            Favorites = (s.Toolbox?.Favorites ?? []).Where(key => ToolCatalog.Find(key) != null).Distinct().ToList(),
            Disabled = (s.Toolbox?.Disabled ?? []).Where(key => ToolCatalog.Find(key) != null).ToHashSet()
        };
        s.Appearance = (s.Appearance ?? new()).Normalize();
        s.RecentMd ??= "";
        s.RecentFiles ??= new List<string>();
        s.RecentFiles.RemoveAll(string.IsNullOrWhiteSpace);
        s.LastTool = string.IsNullOrWhiteSpace(s.LastTool) ? "todo" : s.LastTool;
        s.OpenPosition = string.IsNullOrWhiteSpace(s.OpenPosition) ? "remember" : s.OpenPosition;
        s.TodoFilter = string.IsNullOrWhiteSpace(s.TodoFilter) ? "all" : s.TodoFilter;
        s.TodoSort = string.IsNullOrWhiteSpace(s.TodoSort) ? "manual" : s.TodoSort;
        if (!double.IsFinite(s.MdSplitRatio)) s.MdSplitRatio = 0.5;
        s.MdSearchFolder ??= "";
        s.TrashRetentionDays = Math.Clamp(s.TrashRetentionDays, 0, 90);

        s.HwMonitorDevice = string.IsNullOrWhiteSpace(s.HwMonitorDevice) ? "" : s.HwMonitorDevice.Trim();
        var rawAnchor = s.HwMonitorAnchor?.Trim().ToLowerInvariant();
        s.HwMonitorAnchor = rawAnchor is "top-left" or "top-center" or "top-right"
            or "bottom-left" or "bottom-center" or "bottom-right" or "custom"
            ? rawAnchor
            : "top-right";
        s.HwMonitorOffsetX = Math.Clamp(s.HwMonitorOffsetX, -4000, 4000);
        s.HwMonitorOffsetY = Math.Clamp(s.HwMonitorOffsetY, -4000, 4000);
        s.HwMonitorOpacity = double.IsFinite(s.HwMonitorOpacity)
            ? Math.Clamp(s.HwMonitorOpacity, 0.0, 0.95)
            : 0.72;
        var rawLayout = s.HwMonitorLayout?.Trim();
        s.HwMonitorLayout = string.Equals(rawLayout, "vertical", StringComparison.OrdinalIgnoreCase)
            ? "vertical"
            : "horizontal";
        s.HwMonitorIntervalMs = Math.Clamp(s.HwMonitorIntervalMs, 500, 10000);
        s.HwMonitorFontSize = double.IsFinite(s.HwMonitorFontSize) && s.HwMonitorFontSize > 0
            ? Math.Clamp(Math.Round(s.HwMonitorFontSize), 9.0, 22.0)
            : 12.0;
        if (!s.HwMonitorShowCpu && !s.HwMonitorShowGpu && !s.HwMonitorShowRam &&
            !s.HwMonitorShowVram && !s.HwMonitorShowNet && !s.HwMonitorShowDisk)
        {
            s.HwMonitorShowCpu = true;
        }
    }

    public static string NormalizeAccentColor(string? value)
    {
        var raw = value?.Trim();
        if (string.IsNullOrEmpty(raw))
            return Services.Theme.AccentBlue;
        if (raw.Length == 7 && raw[0] == '#' && raw.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
            return raw.ToUpperInvariant();
        return Services.Theme.AccentPresets.FirstOrDefault(p => p.Equals(raw, StringComparison.OrdinalIgnoreCase))
            ?? Services.Theme.AccentBlue;
    }

    public static string NormalizeLauncherLayout(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "focus" => "focus",
        "sidebar" => "sidebar",
        _ => "tabs"
    };

    public static string NormalizeDockMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "smart" => "smart",
        "pins" => "pins",
        "full" => "full",
        "hidden" => "hidden",
        _ => DefaultDockMode
    };

    public static string NormalizeLauncherViewMode(string? value)
    {
        var raw = value?.Trim();
        return string.Equals(raw, "list", StringComparison.OrdinalIgnoreCase)
            ? "list"
            : "grid";
    }

    internal void Normalize() => Normalize(this);

    [System.Text.Json.Serialization.JsonIgnore]
    internal bool PendingSave { get; private set; }

    public void Save() => TrySave();

    internal SaveResult TrySave()
    {
        if (LastLoadFailed || SuppressSaveForRestore) return SaveResult.Protected;
        Exception? saveFailure = null;
        lock (SyncLock)
        {
            if (LastLoadFailed || SuppressSaveForRestore) return SaveResult.Protected;
            try
            {
                Directory.CreateDirectory(Dir);
                var json = JsonSerializer.Serialize(this, AppSettingsJsonContext.Default.AppSettings);
                AtomicFile.WriteAllText(FilePath, json);
                PendingSave = false;
            }
            catch (Exception ex)
            {
                AppLog.Error("AppSettings.Save", ex, $"Failed to save {FilePath}");
                PendingSave = true;
                saveFailure = ex;
            }
        }
        // 锁外触发，避免订阅者回调再入 AppSettings 的锁导致死锁
        if (saveFailure != null)
        {
            RaiseSaveFailed(saveFailure);
            return SaveResult.Failed;
        }
        return new(SaveOutcome.Saved, DataChanges.Record(Dir));
    }

    /// <summary>用户确认后重置损坏的设置：解除只读保护、写入全新安装缺省设置并刷新 Current 实例</summary>
    public static AppSettings ResetAfterCorruption()
    {
        Exception? resetFailure = null;
        AppSettings fresh;
        lock (SyncLock)
        {
            fresh = CreateFreshInstallDefaults();
            var dir = Dir;
            try
            {
                Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(fresh, AppSettingsJsonContext.Default.AppSettings);
                AtomicFile.WriteAllText(FilePath, json);
                LastLoadFailed = false;
                LastLoadBackupPath = null;
            }
            catch (Exception ex)
            {
                AppLog.Error("AppSettings.ResetAfterCorruption", ex, $"Failed to reset {FilePath}");
                resetFailure = ex;
            }

            _currentDir = dir;
            _current = fresh;
        }
        // 锁外触发，避免订阅者回调再入 AppSettings 的锁导致死锁
        if (resetFailure != null) RaiseSaveFailed(resetFailure);
        return fresh;
    }

    internal static void ResetCurrentForTests()
    {
        lock (SyncLock)
        {
            _current = null;
            _currentDir = null;
            LastLoadFailed = false;
            SuppressSaveForRestore = false;
            LastLoadBackupPath = null;
        }
        Volatile.Write(ref _lastSaveFailedNotifyTickMs, 0);
    }
}
