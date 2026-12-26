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

    public static bool IsRunValuePointingToExe(string? existingRunValue, string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(existingRunValue) || string.IsNullOrWhiteSpace(currentExePath))
            return false;
        var regExe = ExtractExePath(existingRunValue);
        if (string.IsNullOrWhiteSpace(regExe))
            return false;
        try
        {
            return string.Equals(
                System.IO.Path.GetFullPath(regExe),
                System.IO.Path.GetFullPath(currentExePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(regExe, currentExePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>检测 HKCU\...\Run\JeffBox 是否已指向当前可执行文件（如安装器勾选 autostart 后首次启动）</summary>
    public static bool IsAutoStartRegistered(string? exePath = null, bool? isSandbox = null, RegistryKey? root = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return false;
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        root ??= Registry.CurrentUser;
        try
        {
            var runVal = ReadValue(root, RunKeyPath, RunValueName);
            return IsRunValuePointingToExe(runVal, exePath);
        }
        catch (Exception ex)
        {
            AppLog.Warn("SystemIntegration.IsAutoStartRegistered", "Failed reading Run registry value", ex);
            return false;
        }
    }

    internal const string InstallerKey = @"Software\JeffBox\Setup";
    internal static void ApplyInstallerChoice(AppSettings settings, string? exe = null, RegistryKey? root = null)
    {
        if (root == null && AppPaths.IsSandbox || AppSettings.LastLoadFailed) return;
        exe ??= Environment.ProcessPath;
        root ??= Registry.CurrentUser;
        try
        {
            using var key = root.OpenSubKey(InstallerKey, writable: true);
            if (exe == null || key?.GetValue("ApplyStartupFor") is not string staged ||
                !string.Equals(exe, staged, StringComparison.OrdinalIgnoreCase)) return;
            settings.AutoStart = IsAutoStartRegistered(exe, isSandbox: false, root);
            if (settings.TrySave().Success) key.DeleteValue("ApplyStartupFor", false);
        }
        catch (Exception ex) { AppLog.Warn("Installer.AutoStart", "Could not apply installer choice.", ex); }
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

    /// <param name="root">注册表根键；默认 HKCU，测试可注入独立根键避免触碰真实关联</param>
    public static void ApplyMdAssociation(bool on, string? exePath = null, bool? isSandbox = null, RegistryKey? root = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;
        root ??= Registry.CurrentUser;

        if (on)
        {
            EnsureMdProgId(root, exePath);
            foreach (var extName in MdExtensions)
            {
                SetValueIfChanged(root, @"Software\Classes\" + extName, "", MdProgId);
                SetValueIfChanged(root, @"Software\Classes\" + extName + @"\OpenWithProgids",
                    MdProgId, string.Empty);
            }
        }
        else
        {
            // 若 ProgId 已存在且路径失效则顺手自愈；全新安装默认关闭时不主动写入 ProgId
            var existingOpen = ReadValue(root, MdProgIdCommandKeyPath, "");
            var existingIcon = ReadValue(root, MdProgIdIconKeyPath, "");
            if (!string.IsNullOrWhiteSpace(existingOpen) || !string.IsNullOrWhiteSpace(existingIcon))
                EnsureMdProgId(root, exePath);

            foreach (var extName in MdExtensions)
            {
                using var ro = root.OpenSubKey(@"Software\Classes\" + extName, writable: false);
                if (ro?.GetValue("") as string != MdProgId) continue;
                // 删除默认值让合并视图自然回退 HKLM 等机器级来源；写空串会残留“值存在”语义继续遮蔽，
                // 且 --unregister / 移除集成也清不掉（空串不等于本程序 ProgId）
                using var rw = root.OpenSubKey(@"Software\Classes\" + extName, writable: true);
                rw?.DeleteValue("", throwOnMissingValue: false);
            }
        }
    }

    static void EnsureMdProgId(RegistryKey root, string exePath)
    {
        SetValueIfChanged(root, MdProgIdKeyPath, "", "JeffBox Markdown Document");
        SetValueIfChanged(root, MdProgIdCommandKeyPath, "", BuildOpenCommand(exePath));
        SetValueIfChanged(root, MdProgIdIconKeyPath, "", BuildIconCommand(exePath));
    }

    /// <summary>启动时自愈注册表路径（exe 移动目录或升级改名后自动更新）</summary>
    public static void HealOnStartup(bool autoStart, bool mdAssociate, string? exePath = null,
        bool? isSandbox = null, bool registerOpenWith = true)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        exePath ??= Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        try
        {
            if (registerOpenWith) RegisterOpenWith(exePath, isSandbox: false);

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
    /// <param name="root">注册表根键；默认 HKCU，测试可注入独立根键避免触碰真实关联</param>
    public static void RemoveAllIntegration(bool? isSandbox = null, RegistryKey? root = null)
    {
        if (isSandbox ?? AppPaths.IsSandbox) return;
        root ??= Registry.CurrentUser;

        try
        {
            using (var runKey = root.OpenSubKey(RunKeyPath, writable: true))
                runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);

            root.DeleteSubKeyTree(OpenWithAppKeyPath, throwOnMissingSubKey: false);
            using (var setup = root.OpenSubKey(InstallerKey, writable: true))
                setup?.DeleteValue("ApplyStartupFor", false);

            foreach (var extName in MdExtensions)
            {
                using (var extKey = root.OpenSubKey(@"Software\Classes\" + extName, writable: true))
                {
                    // 空串默认值是旧版本「关闭关联」写入的本程序残留，同样会遮蔽机器级关联，一并删除；
                    // 其余非空 ProgId 属于其他程序，不动
                    if (extKey != null && extKey.GetValue("") is string cur && (cur == MdProgId || cur.Length == 0))
                        extKey.DeleteValue("", throwOnMissingValue: false);
                }

                using (var progIdsKey = root.OpenSubKey(@"Software\Classes\" + extName + @"\OpenWithProgids", writable: true))
                    progIdsKey?.DeleteValue(MdProgId, throwOnMissingValue: false);
            }

            root.DeleteSubKeyTree(MdProgIdKeyPath, throwOnMissingSubKey: false);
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
