using System.Globalization;
using System.IO;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// 中文拼音首字母推导与模糊子序列匹配（零第三方包）。
/// 一级汉字（3,755 字）使用 GB2312 区位码表精确映射；二级/扩展汉字回退至 zh-CN 拼音排序比较。
/// </summary>
public static class Pinyin
{
    static readonly Encoding? Gb2312;
    static readonly CompareInfo? ZhCompare;

    // GB2312 一级汉字拼音首字母区位码下界（0xB0A1..0xD7F9，不含 i/u/v）
    static readonly (int Code, char Letter)[] GbBounds =
    [
        (0xB0A1, 'a'), (0xB0C5, 'b'), (0xB2C1, 'c'), (0xB4EE, 'd'), (0xB6EA, 'e'),
        (0xB7A2, 'f'), (0xB8C1, 'g'), (0xB9FE, 'h'), (0xBBF7, 'j'), (0xBFA6, 'k'),
        (0xC0AC, 'l'), (0xC2E8, 'm'), (0xC4C3, 'n'), (0xC5B6, 'o'), (0xC5BE, 'p'),
        (0xC6DA, 'q'), (0xC8BB, 'r'), (0xC8F6, 's'), (0xCBFA, 't'), (0xCDDA, 'w'),
        (0xCEF4, 'x'), (0xD1B9, 'y'), (0xD4D1, 'z'),
    ];

    // Windows zh-CN 默认拼音序各首字母起点锚字（覆盖 GB2312 二级字及扩展汉字）
    static readonly (string Anchor, char Letter)[] ZhAnchors =
    [
        ("吖", 'a'), ("八", 'b'), ("擦", 'c'), ("搭", 'd'), ("妸", 'e'),
        ("发", 'f'), ("旮", 'g'), ("哈", 'h'), ("丌", 'j'), ("咔", 'k'),
        ("垃", 'l'), ("妈", 'm'), ("拿", 'n'), ("噢", 'o'), ("妑", 'p'),
        ("七", 'q'), ("然", 'r'), ("撒", 's'), ("他", 't'), ("屲", 'w'),
        ("夕", 'x'), ("丫", 'y'), ("匝", 'z'),
    ];

    static Pinyin()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
        try { Gb2312 = Encoding.GetEncoding("GB2312"); } catch { }
        try { ZhCompare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo; } catch { }
    }

    /// <summary>获取单个字符的拼音首字母或 ASCII 字母/数字（小写）；非汉字且非字母数字返回 null</summary>
    public static char? GetInitial(char c)
    {
        if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9')) return c;
        if (c is >= 'A' and <= 'Z') return (char)(c + ('a' - 'A'));
        if (c < '\u4E00' || c > '\u9FFF') return null;

        if (Gb2312 != null)
        {
            Span<char> chars = stackalloc char[1] { c };
            Span<byte> bytes = stackalloc byte[4];
            if (Gb2312.GetBytes(chars, bytes) == 2)
            {
                int code = (bytes[0] << 8) | bytes[1];
                if (code >= 0xB0A1 && code <= 0xD7F9)
                {
                    for (int i = GbBounds.Length - 1; i >= 0; i--)
                    {
                        if (code >= GbBounds[i].Code) return GbBounds[i].Letter;
                    }
                }
            }
        }

        if (ZhCompare != null)
        {
            var s = c.ToString();
            for (int i = ZhAnchors.Length - 1; i >= 0; i--)
            {
                if (ZhCompare.Compare(s, ZhAnchors[i].Anchor) >= 0)
                    return ZhAnchors[i].Letter;
            }
        }

        return null;
    }

    /// <summary>提取字符串的拼音首字母串（保留 ASCII 字母/数字，跳过空格与标点）</summary>
    public static string GetInitials(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var ch = GetInitial(c);
            if (ch.HasValue) sb.Append(ch.Value);
        }
        return sb.ToString();
    }

    /// <summary>
    /// 大小写不敏感的子序列匹配打分。未匹配返回 null；匹配分数越高越靠前。
    /// 连续匹配、词首匹配、前缀/整词匹配获得高加分。
    /// </summary>
    public static int? ScoreSubsequence(string query, string? target)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        if (string.IsNullOrEmpty(target) || query.Length > target.Length) return null;

        int qi = 0;
        int score = 0;
        int prevMatch = -2;
        int firstMatch = -1;
        static char Lower(char c) => c is >= 'A' and <= 'Z' ? (char)(c+32) :
            c<=127 ? c : char.ToLowerInvariant(c);
        char expected = Lower(query[0]);

        for (int ti = 0; ti < target.Length; ti++)
        {
            if (Lower(target[ti]) != expected)
                continue;

            if (firstMatch < 0) firstMatch = ti;
            score += 10;

            if (ti == prevMatch + 1)
                score += 25; // 连续字符加分

            if (ti == 0 || IsBoundary(target[ti - 1], target[ti]))
                score += 20; // 词首 / 驼峰边界加分

            prevMatch = ti;
            if (++qi==query.Length) break;
            expected=Lower(query[qi]);
        }

        if (qi < query.Length) return null;

        // 更早命中、更短目标（更精确）额外加分
        score -= firstMatch * 2;
        score -= Math.Max(0, target.Length - query.Length);

        var subIdx = target.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (subIdx == 0) score += 350;
        else if (subIdx > 0) score += 200;

        if (subIdx==0 && target.Length==query.Length)
            score += 600;

        return score;
    }

    static bool IsBoundary(char prev, char curr)
    {
        if (prev is ' ' or '-' or '_' or '.' or '/' or '\\' or ':') return true;
        return char.IsLower(prev) && char.IsUpper(curr);
    }

    /// <summary>
    /// 对单个启动项进行跨字段模糊打分（支持空格分词 AND 匹配）：
    /// 依次匹配 名称、名称拼音首字母、文件名/主机名、完整路径/参数。
    /// </summary>
    public static int? ScoreItem(string query, string name, string? nameInitials, string path, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;

        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return 0;

        return ScoreTerms(terms, name, nameInitials ?? GetInitials(name), path, ExtractPathLeaf(path), arguments);
    }

    internal static int? ScoreTerms(string[] terms, string name, string initials, string path, string pathLeaf, string? arguments, LaunchItem? item = null)
    {
        int total = 0;

        foreach (var term in terms)
        {
            int? best = null;

            var sName = ScoreSubsequence(term, name);
            if (item is { Aliases.Length: > 0 })
            {
                if (item.FindAlias(term) != null) best = 1100;
                else if (item.Aliases.Contains(term,StringComparison.OrdinalIgnoreCase)) best = 510;
                else if (ScoreSubsequence(term,item.AliasInitials) is int alias) best = 370 + alias * 2;
            }
            if (sName.HasValue)
                best = MaxScore(best, 500 + sName.Value * 2);

            var sPin = ScoreSubsequence(term, initials);
            if (sPin.HasValue)
                best = MaxScore(best, 380 + sPin.Value * 2);

            var sLeaf = ScoreSubsequence(term, pathLeaf);
            if (sLeaf.HasValue)
                best = MaxScore(best, 180 + sLeaf.Value);

            // Neither a path nor arguments can outscore a match worth 120 or more.
            if (!(best>=120) && !string.IsNullOrEmpty(path))
            {
                var idx = path.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                    best = MaxScore(best, 120 - Math.Min(idx, 60));
            }

            if (!(best>=80) && !string.IsNullOrEmpty(arguments))
            {
                var idx = arguments.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                    best = MaxScore(best, 80 - Math.Min(idx, 40));
            }

            if (!best.HasValue) return null;
            total += best.Value;
        }

        return total;
    }

    static int MaxScore(int? current, int candidate) =>
        current.HasValue ? Math.Max(current.Value, candidate) : candidate;

    internal static string ExtractPathLeaf(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile && !uri.IsUnc)
            return string.IsNullOrEmpty(uri.Host) ? path : uri.Host;
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? trimmed : leaf;
    }
}
