using Microsoft.Win32;

namespace TodoApp.Services;

/// <summary>
/// 系统集成管理（开机自启、.md 关联、打开方式）：
/// - 启动时检测并自愈迁移/改名后的可执行文件路径；
/// - 支持 Settings UI 与 `--unregister` 彻底清理 HKCU 集成键；
/// - 在 JEFFBOX_DATA 沙箱下严格跳过所有注册表写入。
/// </summary>
public static class SystemIntegration
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "JeffBox";

    public const string OpenWithAppKeyPath = @"Software\Classes\Applications\JeffBox.exe";
    public const string OpenWithCommandKeyPath = @"Software\Classes\Applications\JeffBox.exe\shell\open\command";

    public const string MdProgId = "JeffBox.Markdown";
    public const string MdProgIdKeyPath = @"Software\Classes\JeffBox.Markdown";
    public const string MdProgIdCommandKeyPath = @"Software\Classes\JeffBox.Markdown\shell\open\command";
    public const string MdProgIdIconKeyPath = @"Software\Classes\JeffBox.Markdown\DefaultIcon";
    public static readonly string[] MdExtensions = [".md", ".markdown"];

    public static string BuildAutoStartCommand(string exePath) => $"\"{exePath}\" --minimized";
    public static string BuildOpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";
    public static string BuildIconCommand(string exePath) => $"\"{exePath}\"";

    public static string? ExtractExePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        var s = commandLine.Trim();
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end > 1)
                return s[1..end];
            return null;
        }
        var space = s.IndexOf(' ');
        return space > 0 ? s[..space] : s;
    }

    public static bool ShouldHealAutoStart(bool autoStartEnabled, string? existingRunValue, string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(currentExePath)) return false;
        if (!autoStartEnabled) return false;
        return !string.Equals(existingRunValue, BuildAutoStartCommand(currentExePath), StringComparison.Ordinal);
    }

    public static bool ShouldHealOpenWith(string? existingOpenCmd, string? friendlyName, string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(currentExePath)) return false;
        return !string.Equals(existingOpenCmd, BuildOpenCommand(currentExePath), StringComparison.Ordinal)
            || !string.Equals(friendlyName, "JeffBox", StringComparison.Ordinal);
    }

    public static bool ShouldHealMdAssociation(
        bool mdAssociateEnabled,
        string? existingOpenCmd,
        string? existingIconCmd,
        string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(currentExePath)) return false;
        var expectedOpen = BuildOpenCommand(currentExePath);
        var expectedIcon = BuildIconCommand(currentExePath);

        if (mdAssociateEnabled)
        {
            return !string.Equals(existingOpenCmd, expectedOpen, StringComparison.Ordinal)
                || !string.Equals(existingIconCmd, expectedIcon, StringComparison.Ordinal);
        }

        // 未开启全局关联但此前已写过 ProgId 项（如右键打开方式）：路径变化时也自愈
        if (!string.IsNullOrWhiteSpace(existingOpenCmd) &&
            !string.Equals(existingOpenCmd, expectedOpen, StringComparison.Ordinal))
            return true;

        if (!string.IsNullOrWhiteSpace(existingIconCmd) &&
            !string.Equals(existingIconCmd, expectedIcon, StringComparison.Ordinal))
            return true;

        return false;
    }

    public static void RegisterOpenWith(string? exePath = null, bool? isSandbox = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        try
        {
            var existingCmd = ReadValue(Registry.CurrentUser, OpenWithCommandKeyPath, null);
            var existingName = ReadValue(Registry.CurrentUser, OpenWithAppKeyPath, "FriendlyAppName");
            if (!ShouldHealOpenWith(existingCmd, existingName, exePath))
                return;

            SetValueIfChanged(Registry.CurrentUser, OpenWithCommandKeyPath, null, BuildOpenCommand(exePath));
            SetValueIfChanged(Registry.CurrentUser, OpenWithAppKeyPath, "FriendlyAppName", "JeffBox");
        }
        catch (Exception ex)
        {
            AppLog.Warn("SystemIntegration.RegisterOpenWith", "Failed registering OpenWith", ex);
        }
    }

    public static void SetAutoStart(bool on, string? exePath = null, bool? isSandbox = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        if (on)
        {
            exePath ??= Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;
            SetValueIfChanged(Registry.CurrentUser, RunKeyPath, RunValueName, BuildAutoStartCommand(exePath));
        }
        else
        {
            using var existing = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (existing?.GetValue(RunValueName) == null) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    public static void ApplyMdAssociation(bool on, string? exePath = null, bool? isSandbox = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        if (on)
        {
            EnsureMdProgId(exePath);
            foreach (var extName in MdExtensions)
            {
                SetValueIfChanged(Registry.CurrentUser, @"Software\Classes\" + extName, "", MdProgId);
                SetValueIfChanged(Registry.CurrentUser, @"Software\Classes\" + extName + @"\OpenWithProgids",
                    MdProgId, string.Empty);
            }
        }
        else
        {
            // 若 ProgId 已存在且路径失效则顺手自愈；全新安装默认关闭时不主动写入 ProgId
            var existingOpen = ReadValue(Registry.CurrentUser, MdProgIdCommandKeyPath, "");
            var existingIcon = ReadValue(Registry.CurrentUser, MdProgIdIconKeyPath, "");
            if (!string.IsNullOrWhiteSpace(existingOpen) || !string.IsNullOrWhiteSpace(existingIcon))
                EnsureMdProgId(exePath);

            foreach (var extName in MdExtensions)
            {
                using var ro = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + extName, writable: false);
                if (ro?.GetValue("") as string != MdProgId) continue;
                using var rw = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + extName, writable: true);
                rw?.SetValue("", "");
            }
        }
    }

    static void EnsureMdProgId(string exePath)
    {
        SetValueIfChanged(Registry.CurrentUser, MdProgIdKeyPath, "", "JeffBox Markdown Document");
        SetValueIfChanged(Registry.CurrentUser, MdProgIdCommandKeyPath, "", BuildOpenCommand(exePath));
        SetValueIfChanged(Registry.CurrentUser, MdProgIdIconKeyPath, "", BuildIconCommand(exePath));
    }

    /// <summary>启动时自愈注册表路径（exe 移动目录或升级改名后自动更新）</summary>
    public static void HealOnStartup(bool autoStart, bool mdAssociate, string? exePath = null, bool? isSandbox = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        try
        {
            RegisterOpenWith(exePath, isSandbox: false);

            var runVal = ReadValue(Registry.CurrentUser, RunKeyPath, RunValueName);
            if (ShouldHealAutoStart(autoStart, runVal, exePath))
                SetAutoStart(true, exePath, isSandbox: false);

            var existingOpen = ReadValue(Registry.CurrentUser, MdProgIdCommandKeyPath, "");
            var existingIcon = ReadValue(Registry.CurrentUser, MdProgIdIconKeyPath, "");
            if (ShouldHealMdAssociation(mdAssociate, existingOpen, existingIcon, exePath))
                ApplyMdAssociation(mdAssociate, exePath, isSandbox: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("SystemIntegration.HealOnStartup", "Failed healing registry paths", ex);
        }
    }

    /// <summary>彻底清理当前用户注册表中的 JeffBox 系统集成项（--unregister 及设置内按钮）</summary>
    public static void RemoveAllIntegration(bool? isSandbox = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;

        try
        {
            using (var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
                runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);

            Registry.CurrentUser.DeleteSubKeyTree(OpenWithAppKeyPath, throwOnMissingSubKey: false);

            foreach (var extName in MdExtensions)
            {
                using (var extKey = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + extName, writable: true))
                {
                    if (extKey != null && extKey.GetValue("") as string == MdProgId)
                        extKey.DeleteValue("", throwOnMissingValue: false);
                }

                using (var progIdsKey = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + extName + @"\OpenWithProgids", writable: true))
                    progIdsKey?.DeleteValue(MdProgId, throwOnMissingValue: false);
            }

            Registry.CurrentUser.DeleteSubKeyTree(MdProgIdKeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("SystemIntegration.RemoveAllIntegration", ex);
            throw;
        }
    }

    static string? ReadValue(RegistryKey root, string subKeyPath, string? name)
    {
        using var key = root.OpenSubKey(subKeyPath, writable: false);
        return key?.GetValue(name) as string;
    }

    internal static void SetValueIfChanged(RegistryKey root, string subKeyPath, string? name, string value)
    {
        using (var existingKey = root.OpenSubKey(subKeyPath, writable: false))
        {
            if (existingKey?.GetValue(name) is string cur && string.Equals(cur, value, StringComparison.Ordinal))
                return;
        }
        using var key = root.CreateSubKey(subKeyPath);
        key.SetValue(name, value);
    }
}
