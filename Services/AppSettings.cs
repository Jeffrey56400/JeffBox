using System.IO;
using System.Text.Json;

namespace TodoApp.Services;

/// <summary>应用设置，保存在 %APPDATA%\JeffBox\settings.json</summary>
public class AppSettings
{
    /// <summary>点关闭时是最小化到托盘（true）还是直接退出（false）</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>全局快捷键（显示/隐藏窗口），空串表示停用</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+T";

    /// <summary>直达各工具页的快捷键，空串表示停用</summary>
    public string HotkeyTodo { get; set; } = "";
    public string HotkeyMd { get; set; } = "";
    public string HotkeyLaunch { get; set; } = "";

    /// <summary>界面语言：zh / en</summary>
    public string Language { get; set; } = "zh";

    /// <summary>主题：light / dark</summary>
    public string Theme { get; set; } = Services.Theme.Light;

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

    /// <summary>MD 工具分屏实时预览开关</summary>
    public bool MdSplit { get; set; }

    /// <summary>MD 工具分屏比例（0..1）</summary>
    public double MdSplitRatio { get; set; } = 0.5;

    /// <summary>MD 工具是否处于预览模式</summary>
    public bool MdPreviewMode { get; set; }

    /// <summary>MD 全文检索上次选择的文件夹</summary>
    public string MdSearchFolder { get; set; } = "";

    static string Dir => AppPaths.DataDir;
    static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly object SyncLock = new();
    static AppSettings? _current;
    static string? _currentDir;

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

    static AppSettings LoadCore()
    {
        var path = FilePath;
        if (!File.Exists(path))
            return new AppSettings();

        string json;
        try
        {
            json = AtomicFile.ReadAllTextWithRetry(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AppSettings();
        }
        catch (Exception ex)
        {
            AppLog.Error("AppSettings.Load", ex, $"Failed to read {path}");
            return new AppSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings)
                           ?? new AppSettings();
            Normalize(settings);
            return settings;
        }
        catch (Exception ex)
        {
            BackupCorruptSettings(path, ex);
            return new AppSettings();
        }
    }

    static void BackupCorruptSettings(string path, Exception ex)
    {
        string? backup = null;
        try
        {
            if (File.Exists(path))
            {
                backup = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                if (File.Exists(backup))
                    backup += "-" + Guid.NewGuid().ToString("N")[..4];
                File.Copy(path, backup, overwrite: false);
            }
        }
        catch (Exception copyEx)
        {
            AppLog.Warn("AppSettings.BackupCorrupt", $"Failed to back up {path}", copyEx);
        }
        AppLog.Error("AppSettings.Load", ex,
            backup != null ? $"Corrupt settings.json backed up to {backup}" : $"Corrupt settings.json at {path}");
    }

    static void Normalize(AppSettings s)
    {
        s.Hotkey ??= "";
        s.HotkeyTodo ??= "";
        s.HotkeyMd ??= "";
        s.HotkeyLaunch ??= "";
        s.Language = string.IsNullOrWhiteSpace(s.Language) ? "zh" : s.Language;
        s.Theme = string.IsNullOrWhiteSpace(s.Theme) ? Services.Theme.Light : s.Theme;
        s.RecentMd ??= "";
        s.RecentFiles ??= new List<string>();
        s.RecentFiles.RemoveAll(string.IsNullOrWhiteSpace);
        s.LastTool = string.IsNullOrWhiteSpace(s.LastTool) ? "todo" : s.LastTool;
        s.OpenPosition = string.IsNullOrWhiteSpace(s.OpenPosition) ? "remember" : s.OpenPosition;
        s.TodoFilter = string.IsNullOrWhiteSpace(s.TodoFilter) ? "all" : s.TodoFilter;
        s.TodoSort = string.IsNullOrWhiteSpace(s.TodoSort) ? "manual" : s.TodoSort;
        if (!double.IsFinite(s.MdSplitRatio)) s.MdSplitRatio = 0.5;
        s.MdSearchFolder ??= "";
    }

    public void Save()
    {
        lock (SyncLock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var json = JsonSerializer.Serialize(this, AppSettingsJsonContext.Default.AppSettings);
                AtomicFile.WriteAllText(FilePath, json);
            }
            catch (Exception ex)
            {
                AppLog.Error("AppSettings.Save", ex, $"Failed to save {FilePath}");
            }
        }
    }

    internal static void ResetCurrentForTests()
    {
        lock (SyncLock)
        {
            _current = null;
            _currentDir = null;
        }
    }
}
