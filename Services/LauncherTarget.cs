using System.IO;
using Microsoft.Win32;

namespace TodoApp.Services;

public enum LaunchTargetKind
{
    Empty,
    Directory,
    File,
    WebUrl,
    Protocol,
    PathCommand,
    Invalid,
}

/// <summary>
/// 启动目标解析与校验：支持本地文件/文件夹、UNC 路径、https/http 网址、系统/应用协议（如 ms-settings:）以及 PATH 命令。
/// </summary>
public static class LauncherTarget
{
    static readonly string[] DefaultPathExts = [".COM", ".EXE", ".BAT", ".CMD", ".VBS", ".JS", ".WSF", ".MSC"];

    public static string UnwrapOuterQuotes(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1].Trim();
        return value;
    }

    /// <summary>识别目标类型；若为本地文件或 PATH 命令，同时返回解析后的可执行文件路径（用于提取图标）。</summary>
    public static LaunchTargetKind Classify(string rawTarget, out string normalized, out string? resolvedExecutable)
    {
        resolvedExecutable = null;
        normalized = UnwrapOuterQuotes((rawTarget ?? "").Trim());
        if (normalized.Length == 0) return LaunchTargetKind.Empty;

        // 1. 先检查 Web URL 与 URI 协议（避免把 https:// 或 ms-settings: 送去做文件探测）
        if (TryParseNonFileUri(normalized, out var uri, out var isWebUrl))
        {
            return isWebUrl ? LaunchTargetKind.WebUrl : LaunchTargetKind.Protocol;
        }

        // 2. file:// URI 转本地路径（仅当显式以 file: 开头时才进入，避免 C:\Users\%USERNAME%\... 被 Uri.IsFile 提前拦截跳过环境变量展开）
        if (normalized.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(normalized, UriKind.Absolute, out uri) && uri.IsFile)
        {
            var local = Environment.ExpandEnvironmentVariables(uri.LocalPath);
            if (Directory.Exists(local)) { resolvedExecutable = local; return LaunchTargetKind.Directory; }
            if (File.Exists(local)) { resolvedExecutable = local; return LaunchTargetKind.File; }
            return LaunchTargetKind.Invalid;
        }

        // 3. 本地文件 / 文件夹 / UNC
        var expanded = Environment.ExpandEnvironmentVariables(normalized);
        if (Directory.Exists(expanded))
        {
            resolvedExecutable = expanded;
            return LaunchTargetKind.Directory;
        }
        if (File.Exists(expanded))
        {
            resolvedExecutable = expanded;
            return LaunchTargetKind.File;
        }

        // 4. 无路径分隔符与冒号时，尝试按 PATH / App Paths 命令解析
        if (!expanded.Contains('\\') && !expanded.Contains('/') && !expanded.Contains(':'))
        {
            resolvedExecutable = ResolveCommandOnPath(expanded);
            if (resolvedExecutable != null)
                return LaunchTargetKind.PathCommand;
        }

        return LaunchTargetKind.Invalid;
    }

    static bool TryParseNonFileUri(string text, out Uri? uri, out bool isWebUrl)
    {
        uri = null;
        isWebUrl = false;
        if (text.StartsWith(@"\\")) return false;

        var colon = text.IndexOf(':');
        if (colon < 2) return false; // 单字母驱动器路径 C:\ 不算协议
        var schemePart = text[..colon];
        if (!IsValidScheme(schemePart)) return false;

        if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || uri.IsFile || uri.IsUnc)
            return false;

        if (uri.Scheme is "http" or "https")
        {
            if (string.IsNullOrWhiteSpace(uri.Host)) return false;
            isWebUrl = true;
            return true;
        }

        // 排除 host:port 形式误判（如 localhost:8080）
        if (uri.Scheme.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return false;
        // 纯数字载荷只有在 scheme 部分形如主机名（含点）时才按 host:port 误判排除；
        // tel:10086 / itms:123456 这类纯数字载荷的协议要允许保存
        var afterColon = text[(colon + 1)..];
        if (afterColon.Length > 0 && int.TryParse(afterColon, out _) &&
            (schemePart.Contains('.') || schemePart.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            return false;

        return true;
    }

    internal static bool IsValidScheme(ReadOnlySpan<char> s)
    {
        if (s.Length < 2 || !char.IsAsciiLetter(s[0])) return false;
        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
                return false;
        }
        return true;
    }

    /// <summary>在 PATH 环境变量和系统 App Paths 注册表中查找可执行命令路径</summary>
    public static string? ResolveCommandOnPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var cmd = UnwrapOuterQuotes(command.Trim());
        if (cmd.Length == 0 || cmd.IndexOfAny(['\\', '/', ':']) >= 0) return null;

        var pathExts = GetPathExtensions();
        var hasExt = Path.HasExtension(cmd);

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var rawDir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = UnwrapOuterQuotes(rawDir);
            if (dir.Length == 0) continue;
            try
            {
                if (hasExt)
                {
                    var direct = Path.Combine(dir, cmd);
                    if (File.Exists(direct)) return direct;
                }
                foreach (var ext in pathExts)
                {
                    var candidate = Path.Combine(dir, cmd + ext);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }
        }

        // 回退查 Windows App Paths（仅只读，支持 chrome / msedge / winword 等未入 PATH 的应用）
        var names = hasExt ? new[] { cmd } : new[] { cmd + ".exe", cmd };
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var name in names)
            {
                try
                {
                    using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{name}");
                    var val = key?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(val)) continue;
                    var candidate = Environment.ExpandEnvironmentVariables(UnwrapOuterQuotes(val.Trim()));
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    static string[] GetPathExtensions()
    {
        var raw = Environment.GetEnvironmentVariable("PATHEXT");
        if (string.IsNullOrWhiteSpace(raw)) return DefaultPathExts;
        var list = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return list.Length > 0 ? list : DefaultPathExts;
    }

    /// <summary>尝试从注册表读取协议关联的可执行文件或图标路径（仅只读，无则回退 null）</summary>
    public static string? ResolveProtocolIconSource(string scheme)
    {
        if (string.IsNullOrWhiteSpace(scheme)) return null;
        try
        {
            using var defIcon = Registry.ClassesRoot.OpenSubKey($@"{scheme}\DefaultIcon");
            var iconVal = defIcon?.GetValue(null) as string;
            var iconPath = ExtractExecutableFromCommandOrIcon(iconVal);
            if (iconPath != null) return iconPath;

            using var cmdKey = Registry.ClassesRoot.OpenSubKey($@"{scheme}\shell\open\command");
            var cmdVal = cmdKey?.GetValue(null) as string;
            return ExtractExecutableFromCommandOrIcon(cmdVal);
        }
        catch
        {
            return null;
        }
    }

    static string? ExtractExecutableFromCommandOrIcon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Environment.ExpandEnvironmentVariables(raw.Trim());
        string candidate;
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end <= 1) return null;
            candidate = s[1..end];
        }
        else
        {
            var comma = s.LastIndexOf(',');
            if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out _))
                candidate = s[..comma].Trim();
            else
            {
                var sp = s.IndexOf(' ');
                candidate = sp > 0 ? s[..sp] : s;
            }
        }
        return File.Exists(candidate) ? candidate : null;
    }

    /// <summary>当名称留空时，按目标自动推导默认展示名称（文件夹保留含点完整目录名，如 v1.1.0 / .vscode）</summary>
    public static string SuggestName(string rawTarget)
    {
        var trimmed = UnwrapOuterQuotes((rawTarget ?? "").Trim());
        if (trimmed.Length == 0) return "";
        if (TryParseNonFileUri(trimmed, out var uri, out var isWeb) && uri != null)
        {
            if (isWeb && !string.IsNullOrEmpty(uri.Host)) return uri.Host;
            return trimmed.TrimEnd(':');
        }

        var pathSource = trimmed;
        if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(trimmed, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
        {
            pathSource = fileUri.LocalPath;
        }

        var hasTrailingSep = pathSource.Length > 1 && (pathSource[^1] == '\\' || pathSource[^1] == '/');
        var pathTrimmed = pathSource.TrimEnd('\\', '/');
        var expandedTrimmed = Environment.ExpandEnvironmentVariables(pathTrimmed);
        var isDir = hasTrailingSep || Directory.Exists(expandedTrimmed);
        var fileName = Path.GetFileName(pathTrimmed);
        if (isDir)
            return string.IsNullOrEmpty(fileName) ? pathSource : fileName;

        var name = Path.GetFileNameWithoutExtension(pathTrimmed);
        if (!string.IsNullOrEmpty(name))
            return name;
        return string.IsNullOrEmpty(fileName) ? pathSource : fileName;
    }
}
