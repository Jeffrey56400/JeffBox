using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using TodoApp.Services;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Image = System.Windows.Controls.Image;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Orientation = System.Windows.Controls.Orientation;

namespace TodoApp;

public enum MdBlockKind
{
    EmptyHint,
    Blank,
    Divider,
    Heading,
    Quote,
    Footnote,
    MathBlock,
    Image,
    Task,
    UnorderedList,
    OrderedList,
    Paragraph,
    Code,
    Table,
}

public sealed record MdOutlineItem(int Level, string Title, int BlockIndex, int StartLine);

public sealed record MdTableRow(IReadOnlyList<string> Cells, bool IsHeader);

public sealed class MdBlock
{
    public MdBlockKind Kind { get; init; }
    public int StartLine { get; set; }
    public int EndLine { get; set; }
    public string Text { get; init; } = "";
    public string Extra { get; init; } = "";
    public int IntParam { get; init; }
    public IReadOnlyList<MdTableRow>? TableRows { get; init; }

    public bool ContentEquals(MdBlock other)
    {
        if (Kind != other.Kind || IntParam != other.IntParam ||
            !string.Equals(Text, other.Text, StringComparison.Ordinal) ||
            !string.Equals(Extra, other.Extra, StringComparison.Ordinal))
            return false;
        if (TableRows == null && other.TableRows == null) return true;
        if (TableRows == null || other.TableRows == null || TableRows.Count != other.TableRows.Count)
            return false;
        for (int i = 0; i < TableRows.Count; i++)
        {
            var a = TableRows[i];
            var b = other.TableRows[i];
            if (a.IsHeader != b.IsHeader || a.Cells.Count != b.Cells.Count) return false;
            for (int c = 0; c < a.Cells.Count; c++)
                if (!string.Equals(a.Cells[c], b.Cells[c], StringComparison.Ordinal))
                    return false;
        }
        return true;
    }
}

public sealed class MdDocument
{
    public required IReadOnlyList<MdBlock> Blocks { get; init; }
    public required IReadOnlyList<MdOutlineItem> Outline { get; init; }
}

/// <summary>
/// 轻量 Markdown 渲染：标题 / 加粗 / 斜体 / 删除线 / ==高亮== / 行内代码 / 代码块 / 引用 / 任务列表 /
/// 有序无序列表（多层）/ 表格 / 分割线 / 链接 / ![图片](附件名) / 脚注（块级定义 + 行内引用）/
/// 行内与块级数学公式。单遍扫描同时产出块模型与大纲索引，支持主题资源动态绑定。
/// </summary>
public static partial class MarkdownLite
{
    static readonly FontFamily Mono = new("Consolas, Courier New");
    static readonly FontFamily MathFont = new("Cambria Math");

    static readonly SolidColorBrush HighlightLight = FrozenBrush("#FFE58A");
    static readonly SolidColorBrush HighlightDark = FrozenBrush("#6B5A18");

    static readonly Thickness ZeroThickness = new(0);
    static readonly Thickness HalfThickness = new(0.5);
    static readonly Thickness QuoteBorderThickness = new(3, 0, 0, 0);
    static readonly Thickness TaskBoxBorderThickness = new(1.4);
    static readonly Thickness MarginText = new(0, 2, 0, 2);
    static readonly Thickness MarginCode = new(0, 3, 0, 3);
    static readonly Thickness MarginQuote = new(0, 3, 0, 3);
    static readonly Thickness MarginImage = new(0, 4, 0, 4);
    static readonly Thickness MarginTable = new(0, 4, 0, 4);
    static readonly Thickness MarginDivider = new(0, 8, 0, 8);
    static readonly Thickness MarginFootnote = new(12, 1, 0, 1);
    static readonly Thickness MarginFootnoteLabel = new(0, -4, 4, 0);
    static readonly Thickness MarginTask = new(2, 2, 0, 2);
    static readonly Thickness MarginTaskBox = new(0, 0, 8, 0);
    static readonly Thickness MarginOrdered = new(2, 1, 0, 1);
    static readonly Thickness PaddingCode = new(10, 7, 10, 7);
    static readonly Thickness PaddingQuote = new(10, 6, 10, 6);
    static readonly Thickness PaddingMath = new(14, 8, 14, 8);
    static readonly Thickness PaddingTableCell = new(8, 5, 8, 5);
    static readonly CornerRadius Radius4 = new(4);
    static readonly CornerRadius Radius8 = new(8);
    static readonly CornerRadius RadiusQuote = new(0, 6, 6, 0);

    static ControlTemplate? _codeScrollTemplate;

    [GeneratedRegex(@"(==[^=\n]+==)|(`[^`\n]+`)|(\*\*[^*\n]+\*\*)|(\*[^*\n]+\*)|(\*[^*\s][^*\n]*\*)|(~~[^~\n]+~~)|(\[[^\]\n]+\]\([^)\n]+\))|(\[\^[^\]\n]+\])|(\$[^\s$](?:[^$\n]*[^\s$])?\$)")]
    private static partial Regex InlineToken();

    [GeneratedRegex(@"^\[([^\]]+)\]\(([^)]+)\)$")]
    private static partial Regex LinkToken();

    [GeneratedRegex(@"^!\[([^\]]*)\]\(([^)]+)\)$")]
    private static partial Regex ImageLine();

    [GeneratedRegex(@"^[-*]\s+\[([\ xX])\]\s+(.*)$")]
    private static partial Regex TaskLine();

    [GeneratedRegex(@"^(\d+)\.\s+(.*)$")]
    private static partial Regex OrderedListLine();

    [GeneratedRegex(@"^\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?$")]
    private static partial Regex TableDivider();

    [GeneratedRegex(@"^\[\^([^\]]+)\]:\s*(.*)$")]
    private static partial Regex FootnoteDef();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.+)$")]
    private static partial Regex UnorderedLine();

    static SolidColorBrush FrozenBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static ControlTemplate GetCodeScrollTemplate()
    {
        if (_codeScrollTemplate != null) return _codeScrollTemplate;
        const string xaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             TargetType="ScrollViewer">
                <Grid Background="Transparent">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="*" />
                        <RowDefinition Height="Auto" />
                    </Grid.RowDefinitions>
                    <ScrollContentPresenter Grid.Row="0" />
                    <ScrollBar x:Name="PART_HorizontalScrollBar"
                               Grid.Row="1"
                               Orientation="Horizontal"
                               Height="7"
                               Margin="0,4,0,0"
                               Background="Transparent"
                               Value="{TemplateBinding HorizontalOffset}"
                               Maximum="{TemplateBinding ScrollableWidth}"
                               ViewportSize="{TemplateBinding ViewportWidth}"
                               Visibility="{TemplateBinding ComputedHorizontalScrollBarVisibility}">
                        <ScrollBar.Template>
                            <ControlTemplate TargetType="ScrollBar">
                                <Grid Background="Transparent">
                                    <Track x:Name="PART_Track" IsDirectionReversed="False">
                                        <Track.DecreaseRepeatButton>
                                            <RepeatButton Command="ScrollBar.PageLeftCommand" Focusable="False" Opacity="0" />
                                        </Track.DecreaseRepeatButton>
                                        <Track.IncreaseRepeatButton>
                                            <RepeatButton Command="ScrollBar.PageRightCommand" Focusable="False" Opacity="0" />
                                        </Track.IncreaseRepeatButton>
                                        <Track.Thumb>
                                            <Thumb>
                                                <Thumb.Template>
                                                    <ControlTemplate TargetType="Thumb">
                                                        <Border x:Name="Thumb" Background="{DynamicResource ScrollThumb}" CornerRadius="3.5" Margin="2,1" Opacity="0.55" />
                                                        <ControlTemplate.Triggers>
                                                            <Trigger Property="IsMouseOver" Value="True">
                                                                <Setter TargetName="Thumb" Property="Opacity" Value="0.95" />
                                                            </Trigger>
                                                        </ControlTemplate.Triggers>
                                                    </ControlTemplate>
                                                </Thumb.Template>
                                            </Thumb>
                                        </Track.Thumb>
                                    </Track>
                                </Grid>
                            </ControlTemplate>
                        </ScrollBar.Template>
                    </ScrollBar>
                </Grid>
            </ControlTemplate>
            """;
        _codeScrollTemplate = (ControlTemplate)XamlReader.Parse(xaml);
        _codeScrollTemplate.Seal();
        return _codeScrollTemplate;
    }

    static void CodeScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && sv.ScrollableWidth > 0)
        {
            sv.ScrollToHorizontalOffset(Math.Clamp(sv.HorizontalOffset - e.Delta, 0, sv.ScrollableWidth));
            e.Handled = true;
            return;
        }

        // 将垂直滚轮转发给外层预览 ScrollViewer，防止光标停在代码块上时无法纵向滚动
        e.Handled = true;
        var parent = VisualTreeHelper.GetParent(sv) as UIElement;
        parent?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sv,
        });
    }

    public static void Render(StackPanel host, string md, Func<string, string?> imageResolver)
    {
        host.Children.Clear();
        try
        {
            foreach (var el in EnumerateBlocks(md, imageResolver))
                host.Children.Add(el);
        }
        catch (Exception ex)
        {
            // 渲染异常绝不冒泡成闪退：显示错误块并保留原文
            AppLog.Error("MarkdownRender", ex);
            var tb = MakeText(Loc.Get("MdRenderFail"), 12.5, FontWeights.Normal, "Danger");
            tb.Margin = new Thickness(0, 0, 0, 8);
            host.Children.Add(tb);
        }
    }

    /// <summary>单遍扫描 Markdown 文本，同时生成块模型列表与大纲索引（Trim 口径统一）</summary>
    public static MdDocument Parse(string? md)
    {
        var blocks = new List<MdBlock>();
        var outline = new List<MdOutlineItem>();

        if (string.IsNullOrWhiteSpace(md))
        {
            blocks.Add(new MdBlock { Kind = MdBlockKind.EmptyHint, StartLine = 0, EndLine = 0 });
            return new MdDocument { Blocks = blocks, Outline = outline };
        }

        var codeBuf = new List<string>();
        var codeStartLine = 0;
        var inCode = false;
        var tableBuf = new List<string>();
        var tableStartLine = 0;
        var inTable = false;

        int pos = 0;
        int lineIdx = 0;
        while (pos <= md.Length)
        {
            int nl = md.IndexOf('\n', pos);
            int end = nl >= 0 ? nl : md.Length;
            int rawLen = end - pos;
            if (rawLen > 0 && md[pos + rawLen - 1] == '\r') rawLen--;
            var rawSpan = md.AsSpan(pos, rawLen);
            var trimSpan = rawSpan.Trim();

            if (trimSpan.StartsWith("```"))
            {
                if (inTable) FlushTable(lineIdx - 1);
                if (inCode)
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Code,
                        StartLine = codeStartLine,
                        EndLine = lineIdx,
                        Text = string.Join("\n", codeBuf),
                    });
                    codeBuf.Clear();
                    inCode = false;
                }
                else
                {
                    codeStartLine = lineIdx;
                    inCode = true;
                }
                goto NextLine;
            }

            if (inCode)
            {
                codeBuf.Add(rawSpan.ToString());
                goto NextLine;
            }

            if (trimSpan.Length > 2 && trimSpan[0] == '|' && trimSpan[^1] == '|')
            {
                if (!inTable)
                {
                    inTable = true;
                    tableStartLine = lineIdx;
                    tableBuf.Clear();
                }
                tableBuf.Add(trimSpan.ToString());
                goto NextLine;
            }

            if (inTable) FlushTable(lineIdx - 1);

            if (trimSpan.Length == 0)
            {
                blocks.Add(new MdBlock { Kind = MdBlockKind.Blank, StartLine = lineIdx, EndLine = lineIdx });
                goto NextLine;
            }

            if (trimSpan.Length == 3 &&
                (trimSpan.SequenceEqual("---") || trimSpan.SequenceEqual("***") || trimSpan.SequenceEqual("___")))
            {
                blocks.Add(new MdBlock { Kind = MdBlockKind.Divider, StartLine = lineIdx, EndLine = lineIdx });
                goto NextLine;
            }

            int hLevel = trimSpan.StartsWith("#### ") ? 4
                : trimSpan.StartsWith("### ") ? 3
                : trimSpan.StartsWith("## ") ? 2
                : trimSpan.StartsWith("# ") ? 1 : 0;
            if (hLevel > 0)
            {
                var headingText = trimSpan[(hLevel + 1)..].TrimStart().ToString();
                var blockIdx = blocks.Count;
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.Heading,
                    StartLine = lineIdx,
                    EndLine = lineIdx,
                    Text = headingText,
                    IntParam = hLevel,
                });
                outline.Add(new MdOutlineItem(hLevel, headingText, blockIdx, lineIdx));
                goto NextLine;
            }

            if (trimSpan.StartsWith("> "))
            {
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.Quote,
                    StartLine = lineIdx,
                    EndLine = lineIdx,
                    Text = trimSpan[2..].ToString(),
                });
                goto NextLine;
            }

            if (trimSpan.Length == 1 && trimSpan[0] == '>')
            {
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.Quote,
                    StartLine = lineIdx,
                    EndLine = lineIdx,
                    Text = "",
                });
                goto NextLine;
            }

            if (trimSpan.StartsWith("$$") && trimSpan.EndsWith("$$") && trimSpan.Length >= 4)
            {
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.MathBlock,
                    StartLine = lineIdx,
                    EndLine = lineIdx,
                    Text = trimSpan[2..^2].Trim().ToString(),
                });
                goto NextLine;
            }

            var tStr = trimSpan.ToString();

            if (tStr.StartsWith("[^", StringComparison.Ordinal))
            {
                var fn = FootnoteDef().Match(tStr);
                if (fn.Success)
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Footnote,
                        StartLine = lineIdx,
                        EndLine = lineIdx,
                        Extra = fn.Groups[1].Value,
                        Text = fn.Groups[2].Value,
                    });
                    goto NextLine;
                }
            }

            if (tStr.StartsWith("![", StringComparison.Ordinal))
            {
                var img = ImageLine().Match(tStr);
                if (img.Success)
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Image,
                        StartLine = lineIdx,
                        EndLine = lineIdx,
                        Extra = img.Groups[1].Value,
                        Text = img.Groups[2].Value.Trim(),
                    });
                    goto NextLine;
                }
            }

            if (tStr.Length >= 5 && (tStr[0] == '-' || tStr[0] == '*'))
            {
                var task = TaskLine().Match(tStr);
                if (task.Success)
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Task,
                        StartLine = lineIdx,
                        EndLine = lineIdx,
                        Text = task.Groups[2].Value.Trim(),
                        IntParam = task.Groups[1].Value.Equals("x", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                    });
                    goto NextLine;
                }
            }

            if (tStr.Length >= 3 && (tStr[0] == '-' || tStr[0] == '*' || tStr[0] == '+') && char.IsWhiteSpace(tStr[1]))
            {
                var rawStr = rawSpan.ToString();
                var ul = UnorderedLine().Match(rawStr);
                if (ul.Success)
                {
                    int depth = 0;
                    foreach (var ch in ul.Groups[1].Value) depth += ch == '\t' ? 2 : 1;
                    depth = Math.Min(depth / 2, 5);
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.UnorderedList,
                        StartLine = lineIdx,
                        EndLine = lineIdx,
                        Text = ul.Groups[2].Value.Trim(),
                        IntParam = depth,
                    });
                    goto NextLine;
                }
            }

            if (char.IsAsciiDigit(tStr[0]))
            {
                var ol = OrderedListLine().Match(tStr);
                if (ol.Success)
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.OrderedList,
                        StartLine = lineIdx,
                        EndLine = lineIdx,
                        Extra = ol.Groups[1].Value,
                        Text = ol.Groups[2].Value,
                    });
                    goto NextLine;
                }
            }

            blocks.Add(new MdBlock
            {
                Kind = MdBlockKind.Paragraph,
                StartLine = lineIdx,
                EndLine = lineIdx,
                Text = tStr,
            });

        NextLine:
            lineIdx++;
            if (nl < 0) break;
            pos = nl + 1;
        }

        if (inCode && codeBuf.Count > 0)
        {
            blocks.Add(new MdBlock
            {
                Kind = MdBlockKind.Code,
                StartLine = codeStartLine,
                EndLine = lineIdx - 1,
                Text = string.Join("\n", codeBuf),
            });
        }
        if (inTable) FlushTable(lineIdx - 1);

        if (blocks.Count == 0)
            blocks.Add(new MdBlock { Kind = MdBlockKind.EmptyHint, StartLine = 0, EndLine = 0 });

        return new MdDocument { Blocks = blocks, Outline = outline };

        void FlushTable(int endLine)
        {
            inTable = false;
            if (tableBuf.Count == 0) return;
            var hasHeader = tableBuf.Count >= 2 && TableDivider().IsMatch(tableBuf[1]);
            int rowCount = hasHeader ? tableBuf.Count - 1 : tableBuf.Count;
            if (rowCount <= 0) { tableBuf.Clear(); return; }

            var rawRows = new List<List<string>>(rowCount);
            int cols = 0;
            for (int r = 0; r < tableBuf.Count; r++)
            {
                if (hasHeader && r == 1) continue;
                var cells = SplitTableCells(tableBuf[r]);
                if (cells.Count > cols) cols = cells.Count;
                rawRows.Add(cells);
            }
            if (cols <= 0) { tableBuf.Clear(); return; }

            var parsedRows = new List<MdTableRow>(rawRows.Count);
            for (int r = 0; r < rawRows.Count; r++)
            {
                var rowCells = rawRows[r];
                while (rowCells.Count < cols) rowCells.Add("");
                parsedRows.Add(new MdTableRow(rowCells, hasHeader && r == 0));
            }

            blocks.Add(new MdBlock
            {
                Kind = MdBlockKind.Table,
                StartLine = tableStartLine,
                EndLine = endLine,
                IntParam = cols,
                TableRows = parsedRows,
            });
            tableBuf.Clear();
        }
    }

    static List<string> SplitTableCells(string line)
    {
        var span = line.AsSpan();
        if (span.Length > 0 && span[0] == '|') span = span[1..];
        if (span.Length > 0 && span[^1] == '|') span = span[..^1];
        var cells = new List<string>();
        while (true)
        {
            int pipe = span.IndexOf('|');
            if (pipe < 0)
            {
                cells.Add(span.Trim().ToString());
                break;
            }
            cells.Add(span[..pipe].Trim().ToString());
            span = span[(pipe + 1)..];
        }
        return cells;
    }

    /// <summary>惰性逐块产出元素：调用方可分块消费，超大文件无需一次性建完整视觉树</summary>
    public static IEnumerable<FrameworkElement> EnumerateBlocks(string md, Func<string, string?> imageResolver)
    {
        var doc = Parse(md);
        foreach (var block in doc.Blocks)
            yield return CreateElement(block, imageResolver);
    }

    public static FrameworkElement CreateElement(MdBlock block, Func<string, string?> imageResolver)
    {
        switch (block.Kind)
        {
            case MdBlockKind.EmptyHint:
                return MakeText(Loc.Get("NoDetails"), 12.5, FontWeights.Normal, "TextFaint");

            case MdBlockKind.Blank:
                return new Border { Height = 6 };

            case MdBlockKind.Divider:
                return MakeDivider();

            case MdBlockKind.Heading:
            {
                var size = block.IntParam switch { 4 => 13.0, 3 => 13.5, 2 => 14.5, _ => 16.5 };
                return MakeHeading(block.Text, size, block.IntParam);
            }

            case MdBlockKind.Quote:
                return MakeQuote(block.Text);

            case MdBlockKind.Footnote:
                return MakeFootnote(block.Extra, block.Text);

            case MdBlockKind.MathBlock:
                return MakeMathBlock(block.Text);

            case MdBlockKind.Image:
                return MakeImage(block.Extra, block.Text, imageResolver);

            case MdBlockKind.Task:
                return MakeTask(block.Text, block.IntParam != 0);

            case MdBlockKind.UnorderedList:
            {
                int depth = block.IntParam;
                var glyph = depth % 3 == 0 ? "\u2022" : depth % 3 == 1 ? "\u25E6" : "\u25AA";
                var tb = MakeText(glyph + "  " + block.Text, depth == 0 ? 12.5 : 12,
                    FontWeights.Normal, "TextBody");
                tb.Margin = new Thickness(2 + depth * 16, 1, 0, 1);
                return tb;
            }

            case MdBlockKind.OrderedList:
            {
                var tb = MakeText(block.Extra + ".  " + block.Text, 12.5, FontWeights.Normal, "TextBody");
                tb.Margin = MarginOrdered;
                return tb;
            }

            case MdBlockKind.Code:
                return MakeCode(block.Text);

            case MdBlockKind.Table:
                return MakeTable(block);

            default:
                return MakeText(block.Text, 12.5, FontWeights.Normal, "TextBody");
        }
    }

    /// <summary>提取块对应的可见纯文本（与 FillInlines 渲染口径一致，供预览搜索定位）</summary>
    public static string GetBlockPlainText(MdBlock block)
    {
        return block.Kind switch
        {
            MdBlockKind.EmptyHint or MdBlockKind.Blank or MdBlockKind.Divider => "",
            MdBlockKind.Code or MdBlockKind.MathBlock => block.Text,
            MdBlockKind.Footnote => block.Extra + " " + StripInlineSyntax(block.Text),
            MdBlockKind.UnorderedList =>
                (block.IntParam % 3 == 0 ? "\u2022" : block.IntParam % 3 == 1 ? "\u25E6" : "\u25AA") + "  " +
                StripInlineSyntax(block.Text),
            MdBlockKind.OrderedList => block.Extra + ".  " + StripInlineSyntax(block.Text),
            MdBlockKind.Table when block.TableRows != null => string.Join("\n",
                block.TableRows.Select(r => string.Join("\t", r.Cells.Select(StripInlineSyntax)))),
            _ => StripInlineSyntax(block.Text),
        };
    }

    public static string StripInlineSyntax(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var matches = InlineToken().Matches(text);
        if (matches.Count == 0) return text;

        var sb = new StringBuilder(text.Length);
        int pos = 0;
        foreach (Match m in matches)
        {
            if (m.Index > pos)
                sb.Append(text, pos, m.Index - pos);
            var tok = m.Value;
            if (tok.StartsWith('`') || tok.StartsWith('$'))
                sb.Append(tok, 1, tok.Length - 2);
            else if (tok.StartsWith("**") || tok.StartsWith("==") || tok.StartsWith("~~"))
                sb.Append(tok, 2, tok.Length - 4);
            else if (tok.StartsWith('*'))
                sb.Append(tok, 1, tok.Length - 2);
            else if (tok.StartsWith("[^"))
                sb.Append(tok, 2, tok.Length - 3);
            else
            {
                var inner = LinkToken().Match(tok);
                if (inner.Success && IsSafeUri(inner.Groups[2].Value))
                    sb.Append(inner.Groups[1].Value);
                else
                    sb.Append(tok);
            }
            pos = m.Index + tok.Length;
        }
        if (pos < text.Length)
            sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    static bool IsSafeUri(string raw)
    {
        try
        {
            var uri = new Uri(raw, UriKind.RelativeOrAbsolute);
            return !uri.IsAbsoluteUri ||
                   uri.Scheme == Uri.UriSchemeHttp ||
                   uri.Scheme == Uri.UriSchemeHttps;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    static Grid MakeTable(MdBlock block)
    {
        var rows = block.TableRows ?? Array.Empty<MdTableRow>();
        var cols = Math.Max(1, block.IntParam);
        var grid = new Grid { Margin = MarginTable };
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            var row = rows[r];
            for (int c = 0; c < cols; c++)
            {
                var cell = new Border
                {
                    BorderThickness = HalfThickness,
                    Padding = PaddingTableCell,
                    Child = MakeText(c < row.Cells.Count ? row.Cells[c] : "", 12,
                        row.IsHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        row.IsHeader ? "TextMain" : "TextBody"),
                };
                cell.SetResourceReference(Border.BorderBrushProperty, "Line");
                if (row.IsHeader)
                    cell.SetResourceReference(Border.BackgroundProperty, "Pill");
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    static FrameworkElement MakeFootnote(string label, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = MarginFootnote };
        var fnLabel = new TextBlock
        {
            Text = label,
            FontSize = 9.5,
            Margin = MarginFootnoteLabel,
            VerticalAlignment = VerticalAlignment.Top,
        };
        fnLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        sp.Children.Add(fnLabel);
        sp.Children.Add(MakeText(text, 11.5, FontWeights.Normal, "TextSub"));
        return sp;
    }

    static FrameworkElement MakeMathBlock(string formula)
    {
        var tb = new TextBlock
        {
            Text = formula,
            FontFamily = MathFont,
            FontStyle = FontStyles.Italic,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
        var bd = new Border
        {
            CornerRadius = Radius8,
            Padding = PaddingMath,
            Margin = MarginImage,
            Child = tb,
        };
        bd.SetResourceReference(Border.BackgroundProperty, "Pill");
        return bd;
    }

    static FrameworkElement MakeDivider()
    {
        var bd = new Border
        {
            Height = 1,
            Margin = MarginDivider,
        };
        bd.SetResourceReference(Border.BackgroundProperty, "Line");
        return bd;
    }

    static FrameworkElement MakeQuote(string text)
    {
        var tb = MakeText(text.Length == 0 ? " " : text, 12.5, FontWeights.Normal, "TextSub");
        var bd = new Border
        {
            BorderThickness = QuoteBorderThickness,
            CornerRadius = RadiusQuote,
            Padding = PaddingQuote,
            Margin = MarginQuote,
            Child = tb,
        };
        bd.SetResourceReference(Border.BorderBrushProperty, "Line");
        bd.SetResourceReference(Border.BackgroundProperty, "Pill");
        return bd;
    }

    static FrameworkElement MakeTask(string text, bool done)
    {
        var box = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = Radius4,
            BorderThickness = TaskBoxBorderThickness,
            Margin = MarginTaskBox,
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.SetResourceReference(Border.BorderBrushProperty, done ? "Accent" : "TrackOff");
        if (done)
        {
            box.SetResourceReference(Border.BackgroundProperty, "Accent");
            var check = new TextBlock
            {
                Text = "\u2713",
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            check.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            box.Child = check;
        }
        var label = MakeText(text, 12.5, FontWeights.Normal, done ? "TextFaint" : "TextBody");
        if (done)
            label.TextDecorations = TextDecorations.Strikethrough;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = MarginTask };
        sp.Children.Add(box);
        sp.Children.Add(label);
        return sp;
    }

    /// <summary>标题块：Tag 记层级（int），笔记工具的大纲侧栏靠它识别与跳转</summary>
    static TextBlock MakeHeading(string text, double size, int level)
    {
        var tb = MakeText(text, size, FontWeights.SemiBold, "TextMain");
        tb.Tag = level;
        return tb;
    }

    static TextBlock MakeText(string text, double size, FontWeight weight, string brushKey)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            FontWeight = weight,
            Margin = MarginText,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        FillInlines(tb, text);
        return tb;
    }

    static Border MakeCode(string code)
    {
        var tb = new TextBlock
        {
            Text = code,
            FontFamily = Mono,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");

        var sv = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            Focusable = false,
            Template = GetCodeScrollTemplate(),
            Content = tb,
        };
        sv.PreviewMouseWheel += CodeScroll_PreviewMouseWheel;

        var bd = new Border
        {
            CornerRadius = Radius8,
            Padding = PaddingCode,
            Margin = MarginCode,
            Child = sv,
        };
        bd.SetResourceReference(Border.BackgroundProperty, "Pill");
        return bd;
    }

    static FrameworkElement MakeImage(string alt, string file, Func<string, string?> resolver)
    {
        var path = resolver(file);
        var bmp = path != null ? MdImageCache.GetOrLoad(path, MdImageCache.DefaultDecodeWidth) : null;
        if (bmp == null)
        {
            var tb = new TextBlock
            {
                Text = $"🖼 {alt} · {Loc.Get("ImageMissing")}",
                FontSize = 11.5,
                Margin = MarginCode,
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFaint");
            return tb;
        }

        return new Border
        {
            // 白色衬底：透明背景的图片在深色界面上也能看清
            Background = Brushes.White,
            CornerRadius = Radius8,
            Margin = MarginImage,
            Child = new Image
            {
                Source = bmp,
                MaxHeight = 260,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
    }

    static void ApplyHighlightBrush(Run run)
    {
        if (System.Windows.Application.Current != null)
            run.SetResourceReference(TextElement.BackgroundProperty, "HighlightBg");
        else
            run.Background = Theme.Current == Theme.Dark ? HighlightDark : HighlightLight;
    }

    static void FillInlines(TextBlock tb, string text)
    {
        var pos = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > pos)
                tb.Inlines.Add(new Run(text[pos..m.Index]));
            var tok = m.Value;
            if (tok.StartsWith('`'))
            {
                var r = new Run(tok[1..^1]) { FontFamily = Mono };
                r.SetResourceReference(TextElement.BackgroundProperty, "Pill");
                tb.Inlines.Add(r);
            }
            else if (tok.StartsWith("**"))
            {
                tb.Inlines.Add(new Bold(new Run(tok[2..^2])));
            }
            else if (tok.StartsWith('*'))
            {
                tb.Inlines.Add(new Italic(new Run(tok[1..^1])));
            }
            else if (tok.StartsWith("=="))
            {
                var r = new Run(tok[2..^2]);
                ApplyHighlightBrush(r);
                tb.Inlines.Add(r);
            }
            else if (tok.StartsWith("~~"))
            {
                tb.Inlines.Add(new Run(tok[2..^2]) { TextDecorations = TextDecorations.Strikethrough });
            }
            else if (tok.StartsWith('$'))
            {
                tb.Inlines.Add(new Run(tok[1..^1])
                {
                    FontFamily = MathFont,
                    FontStyle = FontStyles.Italic,
                });
            }
            else if (tok.StartsWith("[^"))
            {
                // 脚注引用：上标 + 主题色，对应块级的脚注定义
                var r = new Run(tok[2..^1])
                {
                    FontSize = 9.5,
                    BaselineAlignment = BaselineAlignment.Superscript,
                };
                r.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                tb.Inlines.Add(r);
            }
            else
            {
                var inner = LinkToken().Match(tok);
                Inline? linkInline = null;
                if (inner.Success)
                {
                    try
                    {
                        var uri = new Uri(inner.Groups[2].Value, UriKind.RelativeOrAbsolute);
                        // 只允许 http/https，防 file:/javascript: 等协议被拉起
                        if (!uri.IsAbsoluteUri ||
                            uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                        {
                            var link = new Hyperlink(new Run(inner.Groups[1].Value)) { NavigateUri = uri };
                            link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                            link.RequestNavigate += (_, e) =>
                            {
                                try { Process.Start(new ProcessStartInfo(e.Uri.ToString()) { UseShellExecute = true }); }
                                catch (Exception ex) { AppLog.Warn("MarkdownOpenLink", $"Failed to open link {e.Uri}", ex); }
                            };
                            linkInline = link;
                        }
                    }
                    catch (UriFormatException) { }
                }

                if (linkInline != null)
                    tb.Inlines.Add(linkInline);
                else
                    tb.Inlines.Add(new Run(tok)); // 非法链接降级为普通文本
            }
            pos = m.Index + tok.Length;
        }
        if (pos < text.Length)
            tb.Inlines.Add(new Run(text[pos..]));
    }
}
