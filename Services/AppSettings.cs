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

    static string Dir =>
        AppPaths.DataDir;

    static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    static readonly object SyncLock = new();
    static AppSettings? _current;

    /// <summary>进程内共享设置实例（首次访问 Load 一次，之后返回同一实例）</summary>
    public static AppSettings Current
    {
        get
        {
            if (_current != null) return _current;
            lock (SyncLock)
                return _current ??= Load();
        }
    }

    public static AppSettings Load()
    {
        lock (SyncLock)
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
            catch
            {
                // 设置损坏时回退默认值
            }
            return new AppSettings();
        }
    }

    public void Save()
    {
        lock (SyncLock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
            }
            catch
            {
                // 磁盘异常不崩溃
            }
        }
    }
}
