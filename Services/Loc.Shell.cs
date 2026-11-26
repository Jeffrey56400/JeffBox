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
    ];
}
