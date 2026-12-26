using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using PrintDialog = System.Windows.Controls.PrintDialog;

namespace TodoApp.Services;

public enum MdExportConflict { Skip, Rename, Replace, Cancel }

public sealed record MdBatchExportResult(int Succeeded, int Failed, string OutputDir, int Skipped = 0, bool Cancelled = false);

/// <summary>
/// Markdown 导出与打印服务：
/// 1) 单文档导出 HTML（内联浅色/深色 CSS，图片自动转 Base64 内嵌）
/// 2) 打印 / 导出 PDF（WPF FlowDocument + PrintDialog）
/// 3) 文件夹级批量递归导出 HTML
/// </summary>
public static partial class MdExport
{
    static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");
    static readonly FontFamily MonoFont = new("Consolas, Courier New");
    static readonly FontFamily MathFont = new("Cambria Math");

    // 行内语法统一口径（与 MarkdownLite.InlineToken 保持一致）：单星斜体按侧翼规则收紧——
    // 开标记之后、闭标记之前不能是空白（CommonMark 侧翼），"a * b * c" 不再误判为斜体；
    // $…$ 行内公式同理要求内容两端非空白；== 高亮保持现状（内容两侧允许空白）；支持多反引号行内代码与单层平衡括号链接
    [GeneratedRegex(@"(==[^=\n]+==)|(```[^`\n]+```|``[^`\n]+``|`[^`\n]+`)|(\*\*[^*\n]+\*\*)|(\*[^*\s](?:[^*\n]*[^*\s])?\*)|(~~[^~\n]+~~)|(\[(?:[^\[\]\n]|\[[^\[\]\n]*\])+\]\((?:<[^>\r\n]+>(?:[ \t]+[""'][^""'\r\n]*[""'])?|(?:[^()\r\n]|\([^()\r\n]*\))+)\))|(\[\^[^\]\n]+\])|(\$[^\s$](?:[^$\n]*[^\s$])?\$)")]
    private static partial Regex InlineToken();

    [GeneratedRegex(@"^\[((?:[^\[\]\n]|\[[^\[\]\n]*\])+)\]\((<[^>\r\n]+>(?:[ \t]+[""'][^""'\r\n]*[""'])?|(?:[^()\r\n]|\([^()\r\n]*\))+)\)$")]
    private static partial Regex LinkToken();

    // 导出/打印只内嵌图片扩展名白名单内的文件，且单文件不超过上限；超限或类型不符降级为「未内嵌」占位（与文件缺失区分）。
    // 防止 resolver 命中的任意本机文件（如 zip）被全量 Base64 写进导出 HTML，也避免超大文件内存暴涨。预览侧保持宽松。
    internal static readonly HashSet<string> EmbeddableImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg",
    };
    internal const long MaxEmbeddedImageBytes = 8 * 1024 * 1024;

    static bool IsEmbeddableImageFile(string path)
    {
        try
        {
            if (!EmbeddableImageExts.Contains(Path.GetExtension(path))) return false;
            return new FileInfo(path).Length <= MaxEmbeddedImageBytes;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 图片占位文案：文件存在但因类型/大小规则（或解码失败）未内嵌时用 ImageNotEmbedded，
    /// 文件真的不存在时才用 ImageMissing——否则 ico/tif、超大截图会被误报为「附件丢了」。
    /// </summary>
    static string ImagePlaceholderText(bool fileExists) =>
        fileExists ? Loc.Get("ImageNotEmbedded") : Loc.Get("ImageMissing");

    public static string ToHtml(string markdown, Func<string, string?> imageResolver, string title, bool darkTheme)
    {
        var doc = MarkdownLite.Parse(markdown);
        var sb = new StringBuilder(Math.Max(2048, markdown.Length * 2));

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"zh-CN\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>").Append(WebUtility.HtmlEncode(title)).AppendLine("</title>");
        sb.AppendLine("<style>");
        sb.AppendLine(BuildCss(darkTheme));
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<article class=\"md-body\">");

        for (int i = 0; i < doc.Blocks.Count; i++)
        {
            var b = doc.Blocks[i];
            switch (b.Kind)
            {
                case MdBlockKind.EmptyHint:
                    sb.Append("<p class=\"faint\">").Append(WebUtility.HtmlEncode(Loc.Get("NoDetails"))).AppendLine("</p>");
                    break;
                case MdBlockKind.Blank:
                    sb.AppendLine("<div class=\"spacer\"></div>");
                    break;
                case MdBlockKind.Divider:
                    sb.AppendLine("<hr />");
                    break;
                case MdBlockKind.Heading:
                {
                    var lvl = Math.Clamp(b.IntParam, 1, 6);
                    sb.Append($"<h{lvl}>").Append(RenderHtmlInlines(b.Text)).AppendLine($"</h{lvl}>");
                    break;
                }
                case MdBlockKind.Quote:
                    sb.Append("<blockquote>").Append(b.Text.Length == 0 ? "&nbsp;" : RenderHtmlInlines(b.Text)).AppendLine("</blockquote>");
                    break;
                case MdBlockKind.Footnote:
                    sb.Append("<div class=\"footnote\"><sup>").Append(WebUtility.HtmlEncode(b.Extra)).Append("</sup> ")
                      .Append(RenderHtmlInlines(b.Text)).AppendLine("</div>");
                    break;
                case MdBlockKind.MathBlock:
                    sb.Append("<div class=\"math-block\">").Append(WebUtility.HtmlEncode(b.Text)).AppendLine("</div>");
                    break;
                case MdBlockKind.Code:
                    sb.Append("<pre><code>").Append(WebUtility.HtmlEncode(b.Text)).AppendLine("</code></pre>");
                    break;
                case MdBlockKind.Task:
                {
                    var chk = b.IntParam != 0 ? "checked" : "";
                    var doneCls = b.IntParam != 0 ? " task-done" : "";
                    var padStyle = b.Depth > 0 ? $" style=\"padding-left:{b.Depth * 16}px\"" : "";
                    sb.Append($"<div class=\"task-item{doneCls}\"{padStyle}><span class=\"task-box {chk}\">")
                      .Append(b.IntParam != 0 ? "✓" : "")
                      .Append("</span><span>").Append(RenderHtmlInlines(b.Text)).AppendLine("</span></div>");
                    break;
                }
                case MdBlockKind.UnorderedList:
                {
                    var glyph = b.IntParam % 3 == 0 ? "•" : b.IntParam % 3 == 1 ? "◦" : "▪";
                    var pad = 2 + b.IntParam * 16;
                    sb.Append($"<div class=\"ul-item\" style=\"padding-left:{pad}px\"><span class=\"bullet\">{glyph}</span><span>")
                      .Append(RenderHtmlInlines(b.Text)).AppendLine("</span></div>");
                    break;
                }
                case MdBlockKind.OrderedList:
                    sb.Append("<div class=\"ol-item\"><span class=\"ol-num\">").Append(WebUtility.HtmlEncode(b.Extra))
                      .Append(".</span><span>").Append(RenderHtmlInlines(b.Text)).AppendLine("</span></div>");
                    break;
                case MdBlockKind.Table when b.TableRows != null:
                    sb.AppendLine("<table>");
                    foreach (var row in b.TableRows)
                    {
                        var tag = row.IsHeader ? "th" : "td";
                        sb.Append("<tr>");
                        foreach (var cell in row.Cells)
                            sb.Append($"<{tag}>").Append(RenderHtmlInlines(cell)).Append($"</{tag}>");
                        sb.AppendLine("</tr>");
                    }
                    sb.AppendLine("</table>");
                    break;
                case MdBlockKind.Image:
                    AppendHtmlImage(sb, b.Extra, b.Text, imageResolver);
                    break;
                default:
                    sb.Append("<p>").Append(RenderHtmlInlines(b.Text)).AppendLine("</p>");
                    break;
            }
        }

        sb.AppendLine("</article>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    /// <summary>
    /// 导出/打印图片目标归一化求值：依次尝试原始串、剥离 &lt;...&gt; 与标题后的路径、URL 解码（保留字面 '#'）、
    /// 以及剥离 ?query/#fragment 后的原串与 URL 解码路径，确保含 %20、括号、标题或 C# 文件名的图片正常内嵌。
    /// </summary>
    internal static string? ResolveExportImage(string rawPath, Func<string, string?> imageResolver)
    {
        string? firstNonNull = null;
        foreach (var cand in EnumerateImageTargetCandidates(rawPath))
        {
            var r = imageResolver(cand);
            if (r == null) continue;
            firstNonNull ??= r;
            if (File.Exists(r)) return r;
        }
        return firstNonNull;
    }

    internal static IEnumerable<string> EnumerateImageTargetCandidates(string rawPath)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(rawPath) && seen.Add(rawPath))
            yield return rawPath;

        var core = MdAssetCleaner.StripAngleAndTitle(rawPath);
        if (core.Length == 0) yield break;
        if (seen.Add(core)) yield return core;

        var unescapedCore = MdAssetCleaner.UnescapePercentSafe(core);
        if (seen.Add(unescapedCore)) yield return unescapedCore;

        var stripped = MdAssetCleaner.StripQueryAndFragment(core, useLastHash: false);
        if (stripped.Length > 0)
        {
            if (seen.Add(stripped)) yield return stripped;
            var unescapedStripped = MdAssetCleaner.UnescapePercentSafe(stripped);
            if (seen.Add(unescapedStripped)) yield return unescapedStripped;
        }

        if (core.IndexOf('#') != core.LastIndexOf('#'))
        {
            var strippedLast = MdAssetCleaner.StripQueryAndFragment(core, useLastHash: true);
            if (strippedLast.Length > 0)
            {
                if (seen.Add(strippedLast)) yield return strippedLast;
                var unescapedLast = MdAssetCleaner.UnescapePercentSafe(strippedLast);
                if (seen.Add(unescapedLast)) yield return unescapedLast;
            }
        }
    }

    static void AppendHtmlImage(StringBuilder sb, string alt, string rawPath, Func<string, string?> imageResolver)
    {
        var resolved = ResolveExportImage(rawPath, imageResolver);
        var exists = resolved != null && File.Exists(resolved);
        if (exists && resolved != null && IsEmbeddableImageFile(resolved))
        {
            try
            {
                var bytes = File.ReadAllBytes(resolved);
                var mime = GetMimeType(Path.GetExtension(resolved));
                var b64 = Convert.ToBase64String(bytes);
                sb.Append("<div class=\"img-wrap\"><img src=\"data:").Append(mime).Append(";base64,").Append(b64)
                  .Append("\" alt=\"").Append(WebUtility.HtmlEncode(alt)).AppendLine("\" /></div>");
                return;
            }
            catch (Exception ex)
            {
                AppLog.Warn("MdExportHtmlImage", $"Failed to embed image {resolved}", ex);
            }
        }
        sb.Append("<p class=\"faint\">🖼 ").Append(WebUtility.HtmlEncode(alt)).Append(" · ")
          .Append(WebUtility.HtmlEncode(ImagePlaceholderText(exists))).AppendLine("</p>");
    }

    static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream",
    };

    static string RenderHtmlInlines(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var matches = InlineToken().Matches(text);
        if (matches.Count == 0) return WebUtility.HtmlEncode(text);

        var sb = new StringBuilder(text.Length + 32);
        int pos = 0;
        foreach (Match m in matches)
        {
            if (m.Index > pos)
                sb.Append(WebUtility.HtmlEncode(text[pos..m.Index]));
            var tok = m.Value;
            if (tok.StartsWith('`'))
            {
                int ticks = CountLeadingTicks(tok);
                sb.Append("<code>").Append(WebUtility.HtmlEncode(tok[ticks..^ticks])).Append("</code>");
            }
            else if (tok.StartsWith("**"))
                sb.Append("<strong>").Append(WebUtility.HtmlEncode(tok[2..^2])).Append("</strong>");
            else if (tok.StartsWith('*'))
                sb.Append("<em>").Append(WebUtility.HtmlEncode(tok[1..^1])).Append("</em>");
            else if (tok.StartsWith("=="))
                sb.Append("<mark>").Append(WebUtility.HtmlEncode(tok[2..^2])).Append("</mark>");
            else if (tok.StartsWith("~~"))
                sb.Append("<del>").Append(WebUtility.HtmlEncode(tok[2..^2])).Append("</del>");
            else if (tok.StartsWith('$'))
                sb.Append("<span class=\"math-inline\">").Append(WebUtility.HtmlEncode(tok[1..^1])).Append("</span>");
            else if (tok.StartsWith("[^"))
                sb.Append("<sup class=\"fn-ref\">").Append(WebUtility.HtmlEncode(tok[2..^1])).Append("</sup>");
            else
            {
                var inner = LinkToken().Match(tok);
                var linkHref = inner.Success ? MdAssetCleaner.StripAngleAndTitle(inner.Groups[2].Value) : "";
                if (inner.Success && IsSafeHtmlHref(linkHref))
                {
                    sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(linkHref))
                      .Append("\" target=\"_blank\" rel=\"noopener noreferrer\">")
                      .Append(WebUtility.HtmlEncode(inner.Groups[1].Value)).Append("</a>");
                }
                else
                {
                    sb.Append(WebUtility.HtmlEncode(tok));
                }
            }
            pos = m.Index + tok.Length;
        }
        if (pos < text.Length)
            sb.Append(WebUtility.HtmlEncode(text[pos..]));
        return sb.ToString();
    }

    static int CountLeadingTicks(string tok)
    {
        int n = 0;
        while (n < tok.Length / 2 && tok[n] == '`') n++;
        return Math.Max(1, n);
    }

    static bool IsSafeHtmlHref(string raw)
    {
        try
        {
            if (string.IsNullOrEmpty(raw)) return false;
            if (raw.StartsWith('#')) return true;
            // 解析前先拒绝含控制字符（< 0x20，含 tab/CR/LF）的目标：
            // 浏览器解析 href 前会剥离这些字符，"java\tscript:" 之类可借此还原成危险协议绕过白名单
            foreach (var ch in raw)
            {
                if (ch < ' ') return false;
            }
            var uri = new Uri(raw, UriKind.RelativeOrAbsolute);
            return !uri.IsAbsoluteUri || uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
        }
        catch { return false; }
    }

    static string BuildCss(bool dark)
    {
        var bg = dark ? "#171A22" : "#F4F5F8";
        var card = dark ? "#222633" : "#FFFFFF";
        var surface2 = dark ? "#2A2F3C" : "#F3F4FA";
        var pill = dark ? "#2C3140" : "#ECEEF5";
        var line = dark ? "#383E4E" : "#E6E8F1";
        var textMain = dark ? "#EEF0F6" : "#262B3B";
        var textBody = dark ? "#C9CDDA" : "#3A3F55";
        var textSub = dark ? "#8F96AB" : "#8B90A6";
        var textFaint = dark ? "#6A7186" : "#A2A7BC";
        var accent = dark ? "#7B95FF" : "#5B7CFF";
        var hl = dark ? "#6B5A18" : "#FFE58A";

        return $$"""
            * { box-sizing: border-box; }
            body {
                margin: 0; padding: 32px 20px;
                background: {{bg}}; color: {{textBody}};
                font-family: "Segoe UI", "Microsoft YaHei UI", system-ui, sans-serif;
                font-size: 14px; line-height: 1.65;
            }
            .md-body {
                max-width: 860px; margin: 0 auto;
                background: {{card}}; border: 1px solid {{line}};
                border-radius: 14px; padding: 32px 38px;
            }
            h1, h2, h3, h4, h5, h6 { color: {{textMain}}; margin: 16px 0 8px; font-weight: 600; }
            h1 { font-size: 22px; } h2 { font-size: 18px; } h3 { font-size: 15.5px; } h4 { font-size: 14px; } h5 { font-size: 13px; } h6 { font-size: 12.5px; }
            p { margin: 5px 0; }
            .spacer { height: 8px; }
            .faint { color: {{textFaint}}; font-size: 12.5px; }
            hr { border: none; border-top: 1px solid {{line}}; margin: 14px 0; }
            a { color: {{accent}}; text-decoration: none; }
            a:hover { text-decoration: underline; }
            code {
                font-family: Consolas, "Courier New", monospace;
                font-size: 12.5px; background: {{surface2}};
                padding: 1px 5px; border-radius: 4px;
            }
            pre {
                background: {{surface2}}; border-radius: 8px;
                padding: 12px 14px; margin: 8px 0;
                overflow-x: auto;
            }
            pre code { background: transparent; padding: 0; white-space: pre; }
            mark { background: {{hl}}; color: inherit; padding: 0 3px; border-radius: 3px; }
            blockquote {
                margin: 8px 0; padding: 8px 14px;
                border-left: 3px solid {{line}}; background: {{surface2}};
                border-radius: 0 6px 6px 0; color: {{textSub}};
            }
            .math-inline { font-family: "Cambria Math", serif; font-style: italic; }
            .math-block {
                background: {{surface2}}; border-radius: 8px;
                padding: 10px 14px; margin: 8px 0;
                text-align: center; font-family: "Cambria Math", serif;
                font-style: italic; font-size: 15px;
            }
            .fn-ref { color: {{accent}}; font-size: 10px; margin: 0 1px; }
            .footnote { margin: 4px 0 4px 14px; font-size: 12.5px; color: {{textSub}}; }
            .footnote sup { color: {{accent}}; }
            .task-item { display: flex; align-items: center; gap: 8px; margin: 4px 0; }
            .task-box {
                width: 15px; height: 15px; border-radius: 4px;
                border: 1.4px solid {{textFaint}}; display: inline-flex;
                align-items: center; justify-content: center; font-size: 10px; flex-shrink: 0;
            }
            .task-box.checked { background: {{accent}}; border-color: {{accent}}; color: #fff; }
            .task-done { color: {{textFaint}}; text-decoration: line-through; }
            .ul-item, .ol-item { display: flex; gap: 8px; margin: 2px 0; }
            .bullet, .ol-num { flex-shrink: 0; }
            table { border-collapse: collapse; margin: 10px 0; width: auto; max-width: 100%; }
            th, td { border: 1px solid {{line}}; padding: 6px 10px; text-align: left; }
            th { background: {{pill}}; color: {{textMain}}; font-weight: 600; }
            .img-wrap {
                display: inline-block; background: #fff; border-radius: 8px;
                padding: 4px; margin: 8px 0;
            }
            .img-wrap img { max-width: 100%; max-height: 460px; display: block; border-radius: 6px; }
            @media print { body { background: #fff; padding: 0; } .md-body { border: none; max-width: none; } }
            """;
    }

    // ---------- 打印 / PDF (WPF PrintDialog + FlowDocument) ----------

    public static FlowDocument BuildFlowDocument(string markdown, Func<string, string?> imageResolver)
    {
        var parsed = MarkdownLite.Parse(markdown);
        var fgMain = FrozenBrush("#262B3B");
        var fgBody = FrozenBrush("#3A3F55");
        var fgSub = FrozenBrush("#6E738A");
        var fgAccent = FrozenBrush("#5B7CFF");
        var bgSurface = FrozenBrush("#F3F4FA");
        var bgHeader = FrozenBrush("#ECEEF5");
        var borderLine = FrozenBrush("#D6D9E6");
        var bgHighlight = FrozenBrush("#FFE58A");

        var doc = new FlowDocument
        {
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = fgBody,
            Background = Brushes.White,
            PagePadding = new Thickness(48),
        };

        foreach (var b in parsed.Blocks)
        {
            switch (b.Kind)
            {
                case MdBlockKind.EmptyHint:
                    doc.Blocks.Add(new Paragraph(new Run(Loc.Get("NoDetails"))) { Foreground = fgSub, Margin = new Thickness(0, 4, 0, 4) });
                    break;
                case MdBlockKind.Blank:
                    doc.Blocks.Add(new Paragraph { Margin = new Thickness(0, 4, 0, 4) });
                    break;
                case MdBlockKind.Divider:
                    doc.Blocks.Add(new BlockUIContainer(new Border
                    {
                        Height = 1,
                        Background = borderLine,
                        Margin = new Thickness(0, 8, 0, 8),
                    }));
                    break;
                case MdBlockKind.Heading:
                {
                    var p = new Paragraph
                    {
                        FontSize = b.IntParam switch { 6 => 11.5, 5 => 12.2, 4 => 13, 3 => 14.5, 2 => 16.5, _ => 19.5 },
                        FontWeight = FontWeights.SemiBold,
                        Foreground = fgMain,
                        KeepWithNext = true,
                        Margin = new Thickness(0, 10, 0, 4),
                    };
                    FillFlowInlines(p.Inlines, b.Text, fgAccent, bgSurface, bgHighlight);
                    doc.Blocks.Add(p);
                    break;
                }
                case MdBlockKind.Quote:
                {
                    var p = new Paragraph
                    {
                        Foreground = fgSub,
                        Background = bgSurface,
                        BorderBrush = borderLine,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 6, 10, 6),
                        Margin = new Thickness(0, 4, 0, 4),
                    };
                    FillFlowInlines(p.Inlines, b.Text.Length == 0 ? " " : b.Text, fgAccent, bgSurface, bgHighlight);
                    doc.Blocks.Add(p);
                    break;
                }
                case MdBlockKind.Code:
                {
                    doc.Blocks.Add(new Paragraph(new Run(b.Text))
                    {
                        FontFamily = MonoFont,
                        FontSize = 11,
                        Foreground = fgBody,
                        Background = bgSurface,
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 4, 0, 4),
                    });
                    break;
                }
                case MdBlockKind.MathBlock:
                {
                    doc.Blocks.Add(new Paragraph(new Run(b.Text))
                    {
                        FontFamily = MathFont,
                        FontStyle = FontStyles.Italic,
                        FontSize = 13.5,
                        TextAlignment = TextAlignment.Center,
                        Background = bgSurface,
                        Padding = new Thickness(12, 7, 12, 7),
                        Margin = new Thickness(0, 4, 0, 4),
                    });
                    break;
                }
                case MdBlockKind.Footnote:
                {
                    var p = new Paragraph { FontSize = 11, Foreground = fgSub, Margin = new Thickness(12, 2, 0, 2) };
                    p.Inlines.Add(new Run(b.Extra + " ")
                    {
                        FontSize = 9,
                        Foreground = fgAccent,
                        BaselineAlignment = BaselineAlignment.Superscript,
                    });
                    FillFlowInlines(p.Inlines, b.Text, fgAccent, bgSurface, bgHighlight);
                    doc.Blocks.Add(p);
                    break;
                }
                case MdBlockKind.Task:
                {
                    var done = b.IntParam != 0;
                    var p = new Paragraph { Margin = new Thickness(2 + b.Depth * 16, 2, 0, 2) };
                    p.Inlines.Add(new Run(done ? "☑ " : "☐ ") { Foreground = done ? fgAccent : fgSub });
                    var span = new Span();
                    FillFlowInlines(span.Inlines, b.Text, fgAccent, bgSurface, bgHighlight);
                    if (done)
                    {
                        span.Foreground = fgSub;
                        span.TextDecorations = TextDecorations.Strikethrough;
                    }
                    p.Inlines.Add(span);
                    doc.Blocks.Add(p);
                    break;
                }
                case MdBlockKind.UnorderedList:
                {
                    var glyph = b.IntParam % 3 == 0 ? "•  " : b.IntParam % 3 == 1 ? "◦  " : "▪  ";
                    var p = new Paragraph { Margin = new Thickness(4 + b.IntParam * 16, 2, 0, 2) };
                    p.Inlines.Add(new Run(glyph));
                    FillFlowInlines(p.Inlines, b.Text, fgAccent, bgSurface, bgHighlight);
                    doc.Blocks.Add(p);
                    break;
                }
                case MdBlockKind.OrderedList:
                {
                    var p = new Paragraph { Margin = new Thickness(4, 2, 0, 2) };
                    p.Inlines.Add(new Run(b.Extra + ".  "));
                    FillFlowInlines(p.Inlines, b.Text, fgAccent, bgSurface, bgHighlight);
                    doc.Blocks.Add(p);
                    break;
                }
                case MdBlockKind.Table when b.TableRows != null:
                {
                    var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 6) };
                    int cols = Math.Max(1, b.IntParam);
                    for (int c = 0; c < cols; c++) table.Columns.Add(new TableColumn());
                    var rg = new TableRowGroup();
                    foreach (var row in b.TableRows)
                    {
                        var tr = new TableRow();
                        if (row.IsHeader) tr.Background = bgHeader;
                        for (int c = 0; c < cols; c++)
                        {
                            var p = new Paragraph { Margin = new Thickness(0), FontSize = 11.5 };
                            if (row.IsHeader)
                            {
                                p.FontWeight = FontWeights.SemiBold;
                                p.Foreground = fgMain;
                            }
                            FillFlowInlines(p.Inlines, c < row.Cells.Count ? row.Cells[c] : "", fgAccent, bgSurface, bgHighlight);
                            tr.Cells.Add(new TableCell(p)
                            {
                                BorderBrush = borderLine,
                                BorderThickness = new Thickness(0.5),
                                Padding = new Thickness(8, 5, 8, 5),
                            });
                        }
                        rg.Rows.Add(tr);
                    }
                    table.RowGroups.Add(rg);
                    doc.Blocks.Add(table);
                    break;
                }
                case MdBlockKind.Image:
                {
                    var resolved = ResolveExportImage(b.Text, imageResolver);
                    var exists = resolved != null && File.Exists(resolved);
                    if (exists && resolved != null && IsEmbeddableImageFile(resolved))
                    {
                        try
                        {
                            var bytes = File.ReadAllBytes(resolved);
                            using var ms = new MemoryStream(bytes, false);
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();

                            var img = new Image
                            {
                                Source = bmp,
                                MaxWidth = 560,
                                MaxHeight = 360,
                                Stretch = Stretch.Uniform,
                                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                            };
                            doc.Blocks.Add(new BlockUIContainer(img) { Margin = new Thickness(0, 6, 0, 6) });
                            break;
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn("MdExportFlowImage", $"Failed to embed image {resolved}", ex);
                        }
                    }
                    doc.Blocks.Add(new Paragraph(new Run($"🖼 {b.Extra} · {ImagePlaceholderText(exists)}"))
                    {
                        Foreground = fgSub,
                        FontSize = 11,
                        Margin = new Thickness(0, 3, 0, 3),
                    });
                    break;
                }
                default:
                {
                    var p = new Paragraph { Margin = new Thickness(0, 3, 0, 3) };
                    FillFlowInlines(p.Inlines, b.Text, fgAccent, bgSurface, bgHighlight);
                    doc.Blocks.Add(p);
                    break;
                }
            }
        }
        return doc;
    }

    public static bool PrintWithDialog(string markdown, Func<string, string?> imageResolver, string title)
    {
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return false;
        var doc = BuildFlowDocument(markdown, imageResolver);
        doc.PageWidth = dlg.PrintableAreaWidth;
        doc.PageHeight = dlg.PrintableAreaHeight;
        doc.ColumnWidth = dlg.PrintableAreaWidth;
        dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, title);
        return true;
    }

    static void FillFlowInlines(InlineCollection inlines, string text, Brush accent, Brush codeBg, Brush hlBg)
    {
        int pos = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > pos) inlines.Add(new Run(text[pos..m.Index]));
            var tok = m.Value;
            if (tok.StartsWith('`'))
            {
                int ticks = CountLeadingTicks(tok);
                inlines.Add(new Run(tok[ticks..^ticks]) { FontFamily = MonoFont, Background = codeBg });
            }
            else if (tok.StartsWith("**"))
                inlines.Add(new Bold(new Run(tok[2..^2])));
            else if (tok.StartsWith('*'))
                inlines.Add(new Italic(new Run(tok[1..^1])));
            else if (tok.StartsWith("=="))
                inlines.Add(new Run(tok[2..^2]) { Background = hlBg });
            else if (tok.StartsWith("~~"))
                inlines.Add(new Run(tok[2..^2]) { TextDecorations = TextDecorations.Strikethrough });
            else if (tok.StartsWith('$'))
                inlines.Add(new Run(tok[1..^1]) { FontFamily = MathFont, FontStyle = FontStyles.Italic });
            else if (tok.StartsWith("[^"))
                inlines.Add(new Run(tok[2..^1]) { FontSize = 9, Foreground = accent, BaselineAlignment = BaselineAlignment.Superscript });
            else
            {
                var inner = LinkToken().Match(tok);
                var linkHref = inner.Success ? MdAssetCleaner.StripAngleAndTitle(inner.Groups[2].Value) : "";
                if (inner.Success && IsSafeHtmlHref(linkHref))
                    inlines.Add(new Run(inner.Groups[1].Value) { Foreground = accent, TextDecorations = TextDecorations.Underline });
                else
                    inlines.Add(new Run(tok));
            }
            pos = m.Index + tok.Length;
        }
        if (pos < text.Length) inlines.Add(new Run(text[pos..]));
    }

    static SolidColorBrush FrozenBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    // ---------- 文件夹级批量导出 ----------

    public static Task<MdBatchExportResult> BatchExportFolderAsync(
        string sourceDir,
        string outputDir,
        bool darkTheme,
        CancellationToken ct = default,
        Func<IReadOnlyList<string>, Task<MdExportConflict>>? resolve = null)
    {
        return Task.Run(async () =>
        {
            var srcRoot = Path.GetFullPath(sourceDir).TrimEnd('\\', '/');
            var outRoot = Path.GetFullPath(outputDir).TrimEnd('\\', '/');
            int ok = 0, fail = 0, skipped = 0;
            var plan = new List<(string File, string Target, bool Existed)>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in EnumerateMarkdownFiles(srcRoot, outRoot))
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.GetFullPath(Path.Combine(outRoot,
                    Path.ChangeExtension(Path.GetRelativePath(srcRoot, file), ".html")));
                if (!used.Add(target))
                {
                    var prefix = Path.Combine(Path.GetDirectoryName(target)!,
                        $"{Path.GetFileNameWithoutExtension(target)}-{Path.GetExtension(file)[1..].ToLowerInvariant()}");
                    target = prefix + ".html";
                    for (int n = 2; !used.Add(target); n++) target = $"{prefix}-{n}.html";
                }
                plan.Add((file, target, File.Exists(target)));
            }
            var conflicts = plan.Where(x => x.Existed).Select(x => x.Target).ToArray();
            var policy = conflicts.Length > 0 && resolve != null
                ? await resolve(conflicts).ConfigureAwait(false) : MdExportConflict.Skip;
            if (policy == MdExportConflict.Cancel) return new MdBatchExportResult(0, 0, outRoot, Cancelled: true);
            foreach (var (file, target, existed) in plan)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var dst = target;
                    if (existed && policy == MdExportConflict.Skip) { skipped++; continue; }
                    if (existed && policy == MdExportConflict.Rename)
                    {
                        var prefix = Path.Combine(Path.GetDirectoryName(dst)!, Path.GetFileNameWithoutExtension(dst));
                        int suffix = 2;
                        do { dst = $"{prefix}-{suffix++}.html"; } while (File.Exists(dst) || !used.Add(dst));
                    }
                    for (var parent = Path.GetDirectoryName(dst); parent != null; parent = Path.GetDirectoryName(parent))
                    {
                        if (FsWalk.IsExistingLink(parent)) throw new IOException("Linked export destination.");
                        if (parent.Equals(outRoot, StringComparison.OrdinalIgnoreCase)) break;
                    }
                    if (FsWalk.IsExistingLink(dst)) throw new IOException("Linked output file.");
                    var (md, _) = MdFileIo.ReadSmart(file);
                    var docDir = Path.GetDirectoryName(file) ?? srcRoot;
                    string? Resolver(string name)
                    {
                        foreach (var cand in EnumerateImageTargetCandidates(name))
                        {
                            try
                            {
                                if (Path.IsPathRooted(cand))
                                {
                                    if (File.Exists(cand)) return cand;
                                    continue;
                                }
                                var p = Path.GetFullPath(Path.Combine(docDir, cand.Replace('/', Path.DirectorySeparatorChar)));
                                if (File.Exists(p)) return p;
                            }
                            catch { }
                        }
                        return null;
                    }

                    var html = ToHtml(md, Resolver, Path.GetFileNameWithoutExtension(file), darkTheme);
                    AtomicFile.WriteChecked(dst, html, MdFileIo.Utf8NoBom,
                        createOnly: !existed || policy != MdExportConflict.Replace);
                    ok++;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("MdBatchExportFile", $"Failed to export {file}", ex);
                    fail++;
                }
            }
            return new MdBatchExportResult(ok, fail, outRoot, skipped);
        }, ct);
    }

    static IEnumerable<string> EnumerateMarkdownFiles(string root, string excludeDir)
    {
        if (FsWalk.IsExistingLink(root))
            yield break;

        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(dir); }
            catch { continue; }

            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') ||
                    name.Equals("assets", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                    continue;
                var full = Path.GetFullPath(sub).TrimEnd('\\', '/');
                if (full.Equals(excludeDir, StringComparison.OrdinalIgnoreCase))
                    continue;
                // 跳过 junction/symlink（FsWalk 只对名字代理重解析点判为链接，云同步占位目录照常导出）：
                // 指向自身祖先的环状链接会让手工栈无限枚举；属性读取失败时 FsWalk 同样保守跳过
                if (FsWalk.IsLink(sub))
                    continue;
                stack.Push(sub);
            }

            List<string> mdFiles;
            try
            {
                mdFiles = Directory.EnumerateFiles(dir)
                    .Where(f =>
                    {
                        var ext = Path.GetExtension(f);
                        return ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                               ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(f => Path.GetExtension(f).Length)
                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch { continue; }

            foreach (var f in mdFiles)
                yield return f;
        }
    }
}
