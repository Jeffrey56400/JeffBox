using System.Net.Http;
using System.Text.Json;

namespace TodoApp.Services;

public enum UpdateStatus
{
    UpToDate,
    UpdateAvailable,
    Failed,
}

public sealed record ReleaseInfo(string TagName, string ReleaseUrl, string? Name = null)
{
    public IReadOnlyList<ReleaseAsset> Assets { get; init; } = [];
}

public sealed record ReleaseAsset(string Name, string Sha256, long Size, long AssetId = 0);

public sealed record UpdateCheckResult(
    UpdateStatus Status,
    string CurrentVersion,
    string? LatestVersion = null,
    string? ReleaseUrl = null,
    string? ErrorMessage = null)
{
    public string? Source { get; init; }
    public IReadOnlyList<ReleaseAsset> Assets { get; init; } = [];
}

/// <summary>Stable releases and bounded fallback routes for JeffBox.</summary>
public static partial class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/Jeffrey56400/JeffBox/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/Jeffrey56400/JeffBox/releases";
    public static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);

    static readonly string UserAgentValue =
        typeof(UpdateChecker).Assembly.GetName().Version is { } v
            ? $"JeffBox/{v.Major}.{v.Minor}.{v.Build}"
            : "JeffBox/1.4.0";

    static readonly Lazy<HttpClient> LazyClient = new(() =>
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentValue);
        return client;
    });

    /// <summary>解析形如 "v1.0.7" / "1.0.7-beta.1" 的版本串；主/次/修订缺省补 0</summary>
    public static bool TryParseSemVer(string? raw, out Version numeric, out string? preRelease)
    {
        numeric = new Version(0, 0, 0, 0);
        preRelease = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..].TrimStart();

        var plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
        {
            if (plusIdx == s.Length - 1) return false;
            s = s[..plusIdx];
        }

        var dashIdx = s.IndexOf('-');
        string core;
        if (dashIdx >= 0)
        {
            core = s[..dashIdx];
            var pre = s[(dashIdx + 1)..].Trim();
            if (pre.Length == 0)
                return false; // 拒绝空预发布后缀（如 "1.1.0-"），绝不提权为正式版
            foreach (var seg in pre.Split('.'))
            {
                if (seg.Length == 0) return false;
                foreach (var ch in seg)
                {
                    if (!char.IsAsciiLetterOrDigit(ch) && ch != '-')
                        return false;
                }
            }
            preRelease = pre;
        }
        else
        {
            core = s;
        }

        if (string.IsNullOrWhiteSpace(core))
            return false;

        if (!Version.TryParse(core, out var parsed))
            return false;

        numeric = new Version(
            parsed.Major,
            parsed.Minor,
            parsed.Build >= 0 ? parsed.Build : 0,
            parsed.Revision >= 0 ? parsed.Revision : 0);
        return true;
    }

    /// <summary>比较两个版本串（正数表示 left &gt; right；正式版 &gt; 同号预发布版）</summary>
    public static int CompareVersions(string? left, string? right)
    {
        var okL = TryParseSemVer(left, out var vL, out var preL);
        var okR = TryParseSemVer(right, out var vR, out var preR);
        if (!okL && !okR) return 0;
        if (!okL) return -1;
        if (!okR) return 1;

        var cmp = vL.CompareTo(vR);
        if (cmp != 0) return cmp;

        if (preL == null && preR == null) return 0;
        if (preL == null) return 1;
        if (preR == null) return -1;
        return ComparePreRelease(preL, preR);
    }

    static int ComparePreRelease(string preL, string preR)
    {
        var partsL = preL.Split('.');
        var partsR = preR.Split('.');
        var minLen = Math.Min(partsL.Length, partsR.Length);
        for (int i = 0; i < minLen; i++)
        {
            var segL = partsL[i];
            var segR = partsR[i];
            var numL = IsAllAsciiDigits(segL);
            var numR = IsAllAsciiDigits(segR);
            int cmp;
            if (numL && numR)
            {
                cmp = CompareNumericIdentifier(segL, segR);
            }
            else if (numL != numR)
            {
                // SemVer 2.0 §11.4.3: 纯数字标识符优先级低于含字母/连字符的标识符
                cmp = numL ? -1 : 1;
            }
            else
            {
                cmp = string.Compare(segL, segR, StringComparison.OrdinalIgnoreCase);
            }
            if (cmp != 0) return cmp;
        }
        return partsL.Length.CompareTo(partsR.Length);
    }

    static bool IsAllAsciiDigits(string s)
    {
        if (s.Length == 0) return false;
        foreach (var c in s)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return true;
    }

    static int CompareNumericIdentifier(string a, string b)
    {
        var ta = a.TrimStart('0');
        var tb = b.TrimStart('0');
        if (ta.Length != tb.Length)
            return ta.Length.CompareTo(tb.Length);
        return string.CompareOrdinal(ta, tb);
    }

    public static bool IsNewerVersion(string currentVersion, string? latestTag)
    {
        if (!TryParseSemVer(currentVersion, out _, out _) || !TryParseSemVer(latestTag, out _, out _))
            return false;
        return CompareVersions(latestTag, currentVersion) > 0;
    }

    public static string NormalizeDisplayVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..].TrimStart();
        return s;
    }

    public static ReleaseInfo? ParseReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (!root.TryGetProperty("tag_name", out var tagEl) || tagEl.ValueKind != JsonValueKind.String)
                return null;
            var tag = tagEl.GetString()?.Trim();
            if (string.IsNullOrEmpty(tag))
                return null;

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind is JsonValueKind.True ||
                root.TryGetProperty("prerelease", out var preview) && preview.ValueKind is JsonValueKind.True)
                return null;

            string releaseUrl = ReleasesPageUrl;
            if (root.TryGetProperty("html_url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
            {
                var rawUrl = urlEl.GetString()?.Trim();
                if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) &&
                    IsStableTag(tag) && uri.AbsoluteUri == $"{ReleasesPageUrl}/tag/{tag}")
                {
                    releaseUrl = uri.ToString();
                }
            }

            string? name = null;
            if (root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                name = nameEl.GetString()?.Trim();

            return new ReleaseInfo(tag, releaseUrl, name) { Assets = ParseAssets(root, tag) };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static Task<UpdateCheckResult> CheckLatestAsync(string currentVersion,
        CancellationToken ct = default, HttpClient? httpClient = null, bool useMirrors = true,
        UpdateDiagnostics? diagnostics = null) =>
        QueryRoutesAsync(currentVersion, httpClient ?? LazyClient.Value, useMirrors, ct, diagnostics);

}
