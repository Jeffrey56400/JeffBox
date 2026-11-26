namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> ShellStrings() =>
    [
        new("Shell.MaxBtnTip", ("最大化 / 还原", "Maximize / Restore")),
        new("Shell.TrayPendingFmt", ("待办 {0} 项", "{0} pending")),
        new("Shell.CrashTitle", ("JeffBox 遇到意外错误", "JeffBox encountered an unexpected error")),
        new("Shell.CrashRecovered", ("异常已写入 crash.log，应用已尝试继续运行。", "The error was written to crash.log and the app attempted to continue.")),
        new("Shell.CrashFatal", ("发生严重错误，应用无法继续运行，详情已写入 crash.log。", "A fatal error occurred and the app cannot continue. Details were written to crash.log.")),
        new("Shell.BackupInvalidJson", ("备份压缩包中的数据文件格式无效，已取消恢复以保护现有数据。", "The backup archive contains invalid JSON data. Restore was cancelled to protect your data.")),
        new("Shell.LaunchHideLabel", ("快捷启动", "Launcher")),
        new("Shell.LaunchHideToggle", ("启动程序后自动隐藏窗口", "Hide window after launching an app")),
        new("Shell.CloseBtnName", ("关闭", "Close")),
        new("Shell.CloseSettingsTip", ("关闭设置", "Close settings")),
        new("Shell.FirstRunTitle", ("欢迎使用 JeffBox", "Welcome to JeffBox")),
        new("Shell.FirstRunBodyFmt", ("切换工具：Ctrl+1 待办 · Ctrl+2 笔记 · Ctrl+3 启动器（或 Ctrl+Tab）\n全局呼出：{0} · 单击托盘图标切换显示/隐藏", "Switch tools: Ctrl+1 Todo · Ctrl+2 Notes · Ctrl+3 Launcher (or Ctrl+Tab)\nGlobal hotkey: {0} · Click tray icon to show/hide")),
        new("Shell.FirstRunBodyNoHotkey", ("切换工具：Ctrl+1 待办 · Ctrl+2 笔记 · Ctrl+3 启动器（或 Ctrl+Tab）\n单击托盘图标切换显示/隐藏，可在右上角「设置」中配置全局热键", "Switch tools: Ctrl+1 Todo · Ctrl+2 Notes · Ctrl+3 Launcher (or Ctrl+Tab)\nClick tray icon to show/hide, or set a global hotkey in Settings")),
        new("Shell.FirstRunDismiss", ("知道了", "Got it")),
        new("Shell.SettingsCorruptTitle", ("设置文件读取失败", "Failed to read settings")),
        new("Shell.SettingsCorruptMsg", ("settings.json 已损坏并已备份为 .corrupt-*，当前以默认设置运行且暂不写盘以保护原文件。\n\n是否立即重置设置文件并恢复正常保存？", "settings.json is corrupt and was backed up as .corrupt-*. Running with defaults in read-only mode to protect your file.\n\nReset settings now so future changes can be saved?")),
        new("Shell.SettingsCorruptBackupFmt", ("settings.json 已损坏，已备份至：\n{0}\n\n当前以默认设置运行且暂不写盘以保护原文件。是否立即重置设置文件并恢复正常保存？", "settings.json is corrupt and was backed up to:\n{0}\n\nRunning with defaults in read-only mode to protect your file.\n\nReset settings now so future changes can be saved?")),
        new("Shell.SettingsCorruptReset", ("重置设置", "Reset Settings")),
        new("Shell.SettingsCorruptKeepReadOnly", ("暂不重置", "Keep Read-Only")),
        new("Shell.PortableBadge", ("便携模式", "Portable mode")),
        new("Shell.SystemIntegrationLabel", ("系统集成", "System integration")),
        new("Shell.RemoveIntegrationBtn", ("移除系统集成", "Remove integration")),
        new("Shell.RemoveIntegrationHint", ("清除开机自启动、.md 文件关联与右键「打开方式」注册表项", "Remove auto-start, .md association, and Open With registry entries")),
        new("Shell.RemoveIntegrationConfirm", ("将从当前用户的 Windows 注册表中移除 JeffBox 的开机自启、.md 关联与「打开方式」记录（不会删除你的待办、笔记与设置数据）。继续？", "This will remove JeffBox's auto-start, .md file association, and Open With entries from your Windows user registry (your data files will not be deleted). Continue?")),
        new("Shell.RemoveIntegrationDone", ("已移除所有 JeffBox 系统注册表集成项。", "All JeffBox system registry integration entries have been removed.")),
        new("Shell.UpdateBtn", ("检查更新", "Check for updates")),
        new("Shell.UpdateChecking", ("检查中…", "Checking…")),
        new("Shell.UpdateTitle", ("检查更新", "Check for updates")),
        new("Shell.UpdateAvailableFmt", ("发现新版本 v{0}（当前 v{1}），是否打开 GitHub Releases 下载页面？", "New version v{0} is available (current v{1}). Open GitHub Releases to download?")),
        new("Shell.UpdateDownload", ("前往下载", "Download")),
        new("Shell.UpdateUpToDateFmt", ("当前已是最新版本（v{0}）。", "You're up to date (v{0}).")),
        new("Shell.UpdateFailed", ("检查更新失败：无法连接 GitHub Releases，请检查网络后重试。", "Update check failed: could not reach GitHub Releases. Please check your network and try again.")),
        new("Shell.PendingDraftTitle", ("发现未恢复的笔记草稿", "Unsaved note draft found")),
        new("Shell.PendingDraftMsg", ("检测到上次异常退出前自动保存的笔记草稿，是否立即切换到笔记页查看并恢复？", "An auto-saved note draft from an unexpected exit was found. Switch to Notes to review and recover it?")),
        new("Shell.PendingDraftAction", ("前往笔记恢复", "Go to Notes")),
    ];
}
