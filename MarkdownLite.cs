using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Clipboard = TodoApp.Services.AppClipboard;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using Image = System.Windows.Controls.Image;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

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
    public int Depth { get; init; }
    public IReadOnlyList<MdTableRow>? TableRows { get; init; }

    public bool ContentEquals(MdBlock other)
    {
        if (Kind != other.Kind || IntParam != other.IntParam || Depth != other.Depth ||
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
    static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    static readonly SolidColorBrush HighlightLight = FrozenBrush("#FFE58A");
    static readonly SolidColorBrush HighlightDark = FrozenBrush("#6B5A18");

    static readonly Thickness ZeroThickness = new(0);
    static readonly Thickness OneThickness = new(1);
    static readonly Thickness HeaderBottomDividerThickness = new(0, 0, 0, 1);
    static readonly Thickness QuoteBorderThickness = new(3, 0, 0, 0);
    static readonly Thickness TaskBoxBorderThickness = new(1.4);
    static readonly Thickness MarginText = new(0, 2.5, 0, 2.5);
    static readonly Thickness MarginCode = new(0, 5, 0, 5);
    static readonly Thickness MarginQuote = new(0, 4, 0, 4);
    static readonly Thickness MarginImage = new(0, 5, 0, 5);
    static readonly Thickness MarginTable = new(0, 6, 0, 6);
    static readonly Thickness MarginDivider = new(0, 10, 0, 10);
    static readonly Thickness MarginFootnote = new(12, 1.5, 0, 1.5);
    static readonly Thickness MarginFootnoteLabel = new(0, -4, 4, 0);
    static readonly Thickness MarginTask = new(2, 2.5, 0, 2.5);
    static readonly Thickness MarginTaskBox = new(0, 4, 8, 0);
    static readonly Thickness MarginOrdered = new(2, 1.5, 0, 1.5);
    static readonly Thickness PaddingCodeHeader = new(12, 6, 12, 6);
    static readonly Thickness PaddingQuote = new(12, 8, 12, 8);
    static readonly Thickness PaddingMath = new(14, 10, 14, 10);
    static readonly Thickness PaddingTableCell = new(10, 6, 10, 6);
    static readonly CornerRadius Radius4 = new(4);
    static readonly CornerRadius Radius6 = new(6);
    static readonly CornerRadius Radius8 = new(8);

    static ControlTemplate? _codeScrollTemplate;
    static ControlTemplate? _codeCopyBtnTemplate;

    /// <summary>
    /// 已完成任务勾选符号（✓）的 Tag 标记：它是独立的 TextBlock 但不计入 GetBlockPlainText 的纯文本口径，
    /// 预览搜索高亮（MdPreviewSelection.HighlightBlockRange）据此跳过它，避免命中偏移整体左移错位。
    /// </summary>
    public const string TaskCheckGlyphTag = "MdTaskCheckGlyph";

    /// <summary>代码块右上角悬停复制按钮的 Tag 标记。</summary>
    public const string CodeCopyButtonTag = "MdCodeCopyBtn";

    /// <summary>代码块顶部题头栏的 Tag 标记。</summary>
    public const string CodeHeaderBarTag = "MdCodeHeaderBar";

    /// <summary>代码块题头栏左侧语言标签图元的 Tag 标记。</summary>
    public const string CodeLangLabelTag = "MdCodeLangLabel";

    /// <summary>
    /// 本地相对链接允许导航的安全非可执行文件扩展名白名单：
    /// 严禁 .exe/.bat/.cmd/.hta/.lnk/.ps1/.vbs/.js/.msi 等可执行或脚本文件到达 UseShellExecute。
    /// </summary>
    static readonly HashSet<string> SafeNavigateExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".pdf",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg",
        ".html",
    };

    /// <summary>
    /// 附加属性：预览宿主列表设置的链接基目录（当前文档所在目录，如 MdToolView 在 PreviewList 上设置）。
    /// 相对链接仅在该目录下组合出的绝对路径是已存在的白名单普通文件时才会成为可点击链接；
    /// 未设置时相对链接一律降级为纯文本（不交给 ShellExecute 按 PATH/进程 CWD 解析）。
    /// 待办详情等其它 MarkdownLite.Render 调用方不设置该属性，基目录为 null。
    /// </summary>
    public static readonly DependencyProperty LinkBaseDirProperty = DependencyProperty.RegisterAttached(
        "LinkBaseDir", typeof(string), typeof(MarkdownLite), new PropertyMetadata(null));

    /// <summary>
    /// 附加属性：预览宿主提供的交互式任务复选框点击回调（只读文档或禁用时置 null）。
    /// </summary>
    public static readonly DependencyProperty TaskToggleCallbackProperty = DependencyProperty.RegisterAttached(
        "TaskToggleCallback", typeof(Action<MdBlock, bool>), typeof(MarkdownLite), new PropertyMetadata(null));

    /// <summary>
    /// 附加属性：预览宿主提供的链接拦截回调（返回 true 表示已由宿主直接打开，如应用内打开相对 .md/.txt）。
    /// </summary>
    public static readonly DependencyProperty LinkNavigateCallbackProperty = DependencyProperty.RegisterAttached(
        "LinkNavigateCallback", typeof(Func<Uri, bool>), typeof(MarkdownLite), new PropertyMetadata(null));

    // 行内语法统一口径（与 MdExport.InlineToken 保持一致）：单星斜体按侧翼规则收紧——
    // 开标记之后、闭标记之前不能是空白（CommonMark 侧翼），"a * b * c" 不再误判为斜体；
    // $…$ 行内公式同理要求内容两端非空白；== 高亮保持现状（内容两侧允许空白）；支持多反引号行内代码与单层平衡括号链接
    [GeneratedRegex(@"(==[^=\n]+==)|(```[^`\n]+```|``[^`\n]+``|`[^`\n]+`)|(\*\*[^*\n]+\*\*)|(\*[^*\s](?:[^*\n]*[^*\s])?\*)|(~~[^~\n]+~~)|(\[(?:[^\[\]\n]|\[[^\[\]\n]*\])+\]\((?:<[^>\r\n]+>(?:[ \t]+[""'][^""'\r\n]*[""'])?|(?:[^()\r\n]|\([^()\r\n]*\))+)\))|(\[\^[^\]\n]+\])|(\$[^\s$](?:[^$\n]*[^\s$])?\$)")]
    private static partial Regex InlineToken();

    [GeneratedRegex(@"^\[((?:[^\[\]\n]|\[[^\[\]\n]*\])+)\]\((<[^>\r\n]+>(?:[ \t]+[""'][^""'\r\n]*[""'])?|(?:[^()\r\n]|\([^()\r\n]*\))+)\)$")]
    private static partial Regex LinkToken();

    [GeneratedRegex(@"^!\[((?:[^\[\]\n]|\[[^\[\]\n]*\])*)\]\((<[^>\r\n]+>(?:[ \t]+[""'][^""'\r\n]*[""'])?|(?:[^()\r\n]|\([^()\r\n]*\))+)\)$")]
    private static partial Regex ImageLine();

    [GeneratedRegex(@"^(\s*)[-*+]\s+\[([\ xX])\](?:\s+(.*))?$")]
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
                        <RowDefinition Height="Auto" />
                        <RowDefinition Height="*" />
                        <RowDefinition Height="Auto" />
                    </Grid.RowDefinitions>
                    <ContentPresenter Grid.Row="0"
                                      Content="{TemplateBinding Tag}"
                                      HorizontalAlignment="Stretch" />
                    <Border Grid.Row="1" Padding="12,9">
                        <ScrollContentPresenter />
                    </Border>
                    <ScrollBar x:Name="PART_HorizontalScrollBar"
                               Grid.Row="2"
                               Orientation="Horizontal"
                               Height="7"
                               Margin="8,0,8,4"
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

    public static void Render(
        StackPanel host,
        string md,
        Func<string, string?> imageResolver,
        Action<MdBlock, bool>? onTaskToggle = null)
    {
        host.Children.Clear();
        try
        {
            var effectiveToggle = onTaskToggle ?? (host.GetValue(TaskToggleCallbackProperty) as Action<MdBlock, bool>);
            var linkBaseDir = host.GetValue(LinkBaseDirProperty) as string;
            foreach (var el in EnumerateBlocks(md, imageResolver, linkBaseDir, effectiveToggle))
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
        var codeFenceLen = 0;
        var codeLang = "";
        var inCode = false;
        var mathBuf = new List<string>();
        var mathStartLine = 0;
        var inMath = false;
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

            int fenceTicks = CountLeadingBackticks(trimSpan);
            if (inCode)
            {
                // CommonMark 闭合围栏：至少达到开启围栏的反引号数，且剥去首尾空白后仅由反引号组成
                if (fenceTicks >= codeFenceLen && fenceTicks == trimSpan.Length)
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Code,
                        StartLine = codeStartLine,
                        EndLine = lineIdx,
                        Text = string.Join("\n", codeBuf),
                        Extra = codeLang,
                    });
                    codeBuf.Clear();
                    inCode = false;
                    codeFenceLen = 0;
                    codeLang = "";
                }
                else
                {
                    codeBuf.Add(rawSpan.ToString());
                }
                goto NextLine;
            }

            if (inMath)
            {
                if (trimSpan.SequenceEqual("$$"))
                {
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.MathBlock,
                        StartLine = mathStartLine,
                        EndLine = lineIdx,
                        Text = string.Join("\n", mathBuf).Trim(),
                    });
                    mathBuf.Clear();
                    inMath = false;
                }
                else
                {
                    mathBuf.Add(rawSpan.ToString());
                }
                goto NextLine;
            }

            // CommonMark 开启围栏：至少 3 个反引号，且 info string 中不含反引号（排除单行 ```foo``` 行内代码）
            if (fenceTicks >= 3 && trimSpan[fenceTicks..].IndexOf('`') < 0)
            {
                if (inTable) FlushTable(lineIdx - 1);
                var infoSpan = trimSpan[fenceTicks..].Trim();
                int wsIdx = infoSpan.IndexOfAny(' ', '\t');
                codeLang = (wsIdx >= 0 ? infoSpan[..wsIdx] : infoSpan).ToString();
                codeStartLine = lineIdx;
                codeFenceLen = fenceTicks;
                inCode = true;
                goto NextLine;
            }

            if (trimSpan.SequenceEqual("$$"))
            {
                if (inTable) FlushTable(lineIdx - 1);
                mathStartLine = lineIdx;
                inMath = true;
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

            int hLevel = trimSpan.StartsWith("###### ") ? 6
                : trimSpan.StartsWith("##### ") ? 5
                : trimSpan.StartsWith("#### ") ? 4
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

            if (tStr.Length >= 5 && (tStr[0] == '-' || tStr[0] == '*' || tStr[0] == '+'))
            {
                var rawStr = rawSpan.ToString();
                var task = TaskLine().Match(rawStr);
                if (task.Success)
                {
                    int depth = ComputeListIndentDepth(task.Groups[1].Value);
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Task,
                        StartLine = lineIdx,
                        EndLine = lineIdx,
                        Text = task.Groups[3].Success ? task.Groups[3].Value.Trim() : "",
                        IntParam = task.Groups[2].Value.Equals("x", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                        Depth = depth,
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
                    int depth = ComputeListIndentDepth(ul.Groups[1].Value);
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

        // 与中途闭合的围栏产出一致：文件尾未闭合的空围栏也产出一个空 Code 块，
        // 避免同构输入因位置不同块数跳变、增量 diff 时空框出现/消失
        if (inCode)
        {
            blocks.Add(new MdBlock
            {
                Kind = MdBlockKind.Code,
                StartLine = codeStartLine,
                EndLine = lineIdx - 1,
                Text = string.Join("\n", codeBuf),
                Extra = codeLang,
            });
        }
        if (inMath)
        {
            blocks.Add(new MdBlock
            {
                Kind = MdBlockKind.MathBlock,
                StartLine = mathStartLine,
                EndLine = lineIdx - 1,
                Text = string.Join("\n", mathBuf).Trim(),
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
            // 单行 '|x + y|'（无分隔行也无第二行）按普通段落处理，避免数学绝对值等单行竖线被误判为 1×1 表格
            if (tableBuf.Count == 1)
            {
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.Paragraph,
                    StartLine = tableStartLine,
                    EndLine = endLine,
                    Text = tableBuf[0],
                });
                tableBuf.Clear();
                return;
            }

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

    static int CountLeadingBackticks(ReadOnlySpan<char> span)
    {
        int n = 0;
        while (n < span.Length && span[n] == '`') n++;
        return n;
    }

    static int ComputeListIndentDepth(string leadingWhitespace)
    {
        int cols = 0;
        foreach (var ch in leadingWhitespace)
            cols += ch == '\t' ? 2 : 1;
        return Math.Min(cols / 2, 5);
    }

    /// <summary>
    /// 在 Markdown 原文中精确定位指定逻辑行（0-based，与 Parse 的 '\n' 行号口径一致）任务复选框内的单字符偏移（即 `[ ]` / `[x]` 括号内字符下标）。
    /// 不依赖 TextBox 折行后的视觉行号，即便启用了 TextWrapping 或编辑器处于折叠态也能准确定位。
    /// </summary>
    public static bool TryFindTaskCheckCharOffset(string? markdown, int targetLine, out int checkCharIndex)
    {
        checkCharIndex = -1;
        if (string.IsNullOrEmpty(markdown) || targetLine < 0) return false;

        int pos = 0;
        int lineIdx = 0;
        while (pos <= markdown.Length)
        {
            int nl = markdown.IndexOf('\n', pos);
            int end = nl >= 0 ? nl : markdown.Length;
            if (lineIdx == targetLine)
            {
                int rawLen = end - pos;
                if (rawLen > 0 && markdown[pos + rawLen - 1] == '\r') rawLen--;
                var lineStr = markdown.Substring(pos, rawLen);
                var m = TaskLine().Match(lineStr);
                if (!m.Success) return false;
                checkCharIndex = pos + m.Groups[2].Index;
                return true;
            }
            lineIdx++;
            if (nl < 0) break;
            pos = nl + 1;
        }
        return false;
    }

    /// <summary>
    /// 在 WPF TextBox 中通过局部选区替换（Select + SelectedText）切换指定行的任务复选框 `[ ]` ⇄ `[x]`，保留编辑器 Undo 撤销历史。
    /// </summary>
    public static bool TryToggleTaskInTextBox(TextBox editor, int targetLine, bool isChecked)
    {
        if (editor == null || editor.IsReadOnly) return false;
        var text = editor.Text;
        if (!TryFindTaskCheckCharOffset(text, targetLine, out int checkCharIdx))
            return false;

        char current = text[checkCharIdx];
        if (isChecked && (current == 'x' || current == 'X')) return false;
        if (!isChecked && current == ' ') return false;

        editor.Select(checkCharIdx, 1);
        editor.SelectedText = isChecked ? "x" : " ";
        return true;
    }

    static List<string> SplitTableCells(string line)
    {
        var span = line.AsSpan();
        if (span.Length > 0 && span[0] == '|') span = span[1..];
        if (span.Length > 0 && span[^1] == '|') span = span[..^1];
        var cells = new List<string>();
        // 先扫转义与闭合反引号行内代码再切列：'\|' 是字面竖线（归一为 '|'），
        // 行内代码 `a | b` 中的 '|' 保留在单元格内不拆列
        var cur = new StringBuilder();
        var escaped = false;
        int inCodeTicks = 0;
        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i];
            if (escaped)
            {
                if (ch == '|') cur.Append('|');
                else
                {
                    cur.Append('\\');
                    cur.Append(ch);
                }
                escaped = false;
                continue;
            }

            if (inCodeTicks == 0 && ch == '\\')
            {
                escaped = true;
                continue;
            }

            if (ch == '`')
            {
                int run = 1;
                while (i + run < span.Length && span[i + run] == '`') run++;
                cur.Append(span.Slice(i, run));
                if (inCodeTicks == 0)
                {
                    if (HasClosingTickRun(span, i + run, run))
                        inCodeTicks = run;
                }
                else if (inCodeTicks == run)
                {
                    inCodeTicks = 0;
                }
                i += run - 1;
                continue;
            }

            if (ch == '|' && inCodeTicks == 0)
            {
                cells.Add(cur.ToString().Trim());
                cur.Clear();
            }
            else
            {
                cur.Append(ch);
            }
        }
        if (escaped) cur.Append('\\'); // 尾部孤立反斜杠保持原样
        cells.Add(cur.ToString().Trim());
        return cells;
    }

    static bool HasClosingTickRun(ReadOnlySpan<char> span, int from, int tickLen)
    {
        for (int i = from; i <= span.Length - tickLen; i++)
        {
            if (span[i] != '`') continue;
            int run = 1;
            while (i + run < span.Length && span[i + run] == '`') run++;
            if (run == tickLen) return true;
            i += run - 1;
        }
        return false;
    }

    /// <summary>惰性逐块产出元素：调用方可分块消费，超大文件无需一次性建完整视觉树</summary>
    public static IEnumerable<FrameworkElement> EnumerateBlocks(
        string md,
        Func<string, string?> imageResolver,
        string? linkBaseDir = null,
        Action<MdBlock, bool>? onTaskToggle = null)
    {
        var doc = Parse(md);
        foreach (var block in doc.Blocks)
            yield return CreateElement(block, imageResolver, linkBaseDir, onTaskToggle);
    }

    public static FrameworkElement CreateElement(
        MdBlock block,
        Func<string, string?> imageResolver,
        string? linkBaseDir = null,
        Action<MdBlock, bool>? onTaskToggle = null)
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
                var size = block.IntParam switch
                {
                    6 => 12.0,
                    5 => 12.5,
                    4 => 13.0,
                    3 => 14.0,
                    2 => 15.5,
                    _ => 18.5,
                };
                return MakeHeading(block.Text, size, block.IntParam, linkBaseDir);
            }

            case MdBlockKind.Quote:
                return MakeQuote(block.Text, linkBaseDir);

            case MdBlockKind.Footnote:
                return MakeFootnote(block.Extra, block.Text, linkBaseDir);

            case MdBlockKind.MathBlock:
                return MakeMathBlock(block.Text);

            case MdBlockKind.Image:
                return MakeImage(block.Extra, block.Text, imageResolver);

            case MdBlockKind.Task:
                return MakeTask(block, linkBaseDir, onTaskToggle);

            case MdBlockKind.UnorderedList:
            {
                int depth = block.IntParam;
                var glyph = depth % 3 == 0 ? "\u2022" : depth % 3 == 1 ? "\u25E6" : "\u25AA";
                var tb = MakeText(glyph + "  " + block.Text, depth == 0 ? 12.5 : 12,
                    FontWeights.Normal, "TextBody", linkBaseDir);
                tb.Margin = new Thickness(2 + depth * 16, 1, 0, 1);
                return tb;
            }

            case MdBlockKind.OrderedList:
            {
                var tb = MakeText(block.Extra + ".  " + block.Text, 12.5, FontWeights.Normal, "TextBody", linkBaseDir);
                tb.Margin = MarginOrdered;
                return tb;
            }

            case MdBlockKind.Code:
                return MakeCode(block.Text, block.Extra);

            case MdBlockKind.Table:
                return MakeTable(block, linkBaseDir);

            default:
                return MakeText(block.Text, 12.5, FontWeights.Normal, "TextBody", linkBaseDir);
        }
    }

    /// <summary>
    /// 提取块对应的可见纯文本（与 FillInlines 渲染口径一致，供预览搜索定位）。
    /// linkBaseDir 须与渲染时使用的基目录相同，可点击的相对链接才会同样只保留链接文字。
    /// </summary>
    public static string GetBlockPlainText(MdBlock block, string? linkBaseDir = null)
    {
        return block.Kind switch
        {
            MdBlockKind.EmptyHint or MdBlockKind.Blank or MdBlockKind.Divider => "",
            MdBlockKind.Code or MdBlockKind.MathBlock => block.Text,
            MdBlockKind.Footnote => block.Extra + " " + StripInlineSyntax(block.Text, linkBaseDir),
            MdBlockKind.UnorderedList =>
                (block.IntParam % 3 == 0 ? "\u2022" : block.IntParam % 3 == 1 ? "\u25E6" : "\u25AA") + "  " +
                StripInlineSyntax(block.Text, linkBaseDir),
            MdBlockKind.OrderedList => block.Extra + ".  " + StripInlineSyntax(block.Text, linkBaseDir),
            MdBlockKind.Table when block.TableRows != null => string.Join("\n",
                block.TableRows.Select(r => string.Join("\t", r.Cells.Select(c => StripInlineSyntax(c, linkBaseDir))))),
            _ => StripInlineSyntax(block.Text, linkBaseDir),
        };
    }

    public static string StripInlineSyntax(string text, string? linkBaseDir = null)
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
            if (tok.StartsWith('`'))
            {
                int ticks = CountLeadingInlineTicks(tok);
                sb.Append(tok, ticks, tok.Length - ticks * 2);
            }
            else if (tok.StartsWith('$'))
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
                if (inner.Success && IsSafeUri(inner.Groups[2].Value, linkBaseDir))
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

    static int CountLeadingInlineTicks(string tok)
    {
        int n = 0;
        while (n < tok.Length / 2 && tok[n] == '`') n++;
        return Math.Max(1, n);
    }

    internal static bool IsUncPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var s = path.AsSpan().TrimStart();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        return s.StartsWith(@"\\", StringComparison.Ordinal) || s.StartsWith("//", StringComparison.Ordinal);
    }

    public static bool IsSafeNavigateExtension(string? ext) =>
        !string.IsNullOrEmpty(ext) && SafeNavigateExtensions.Contains(ext);

    /// <summary>
    /// 预览链接安全白名单（供纯文本提取等场景使用；传入与渲染相同的基目录以保证口径一致）：
    /// 绝对 URI 仅放行 http / https / mailto；无基目录时相对链接按不可点击处理。
    /// </summary>
    static bool IsSafeUri(string raw, string? linkBaseDir = null) => TryGetSafeNavigateUri(raw, linkBaseDir, out _);

    /// <summary>
    /// 判定预览链接是否允许导航，并给出导航目标：
    /// 1) 解析前先拒绝含控制字符（&lt; 0x20，含 tab/CR/LF）的目标，防止 "java\tscript:" 之类借控制字符绕过协议白名单；
    /// 2) 绝对 URI 仅放行 http / https / mailto，file 等字面量协议一律拒绝；
    /// 3) 相对链接先剥离 &lt;...&gt;/标题，支持剥离 ?query/#fragment 与 URL 解码（%20 等），拒绝 UNC 基目录同步磁盘 I/O，
    ///    且强制执行安全非可执行扩展名白名单（.md/.markdown/.txt/.pdf/.png/.jpg/.jpeg/.gif/.webp/.svg/.html），
    ///    严禁 .exe/.bat/.cmd/.hta/.lnk/.ps1/.vbs/.js/.msi 等可执行或脚本文件到达 UseShellExecute。
    /// </summary>
    public static bool TryGetSafeNavigateUri(string raw, string? linkBaseDir, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrEmpty(raw)) return false;
        foreach (var ch in raw)
        {
            if (ch < ' ') return false; // 控制字符（tab/CR/LF 及其它 <0x20）先拒绝再解析
        }

        var cleaned = MdAssetCleaner.StripAngleAndTitle(raw);
        if (cleaned.Length == 0) return false;
        foreach (var ch in cleaned)
        {
            if (ch < ' ') return false;
        }

        try
        {
            if (Uri.TryCreate(cleaned, UriKind.RelativeOrAbsolute, out var parsed) && parsed.IsAbsoluteUri)
            {
                if (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps ||
                    parsed.Scheme == Uri.UriSchemeMailto)
                {
                    uri = parsed;
                    return true;
                }
                return false;
            }

            // 相对链接：基目录为空或位于 UNC 网络路径（同步 File.Exists 可能卡死 UI 线程几十秒）时直接拒绝
            if (string.IsNullOrWhiteSpace(linkBaseDir) || IsUncPath(linkBaseDir))
                return false;
            if (cleaned[0] == '/' || cleaned[0] == '\\' || Path.IsPathRooted(cleaned))
                return false;

            var baseFull = Path.GetFullPath(linkBaseDir);
            if (IsUncPath(baseFull)) return false;
            var basePrefix = baseFull.EndsWith(Path.DirectorySeparatorChar)
                ? baseFull
                : baseFull + Path.DirectorySeparatorChar;

            foreach (var rel in EnumerateRelativeLinkCandidates(cleaned))
            {
                if (TryResolveSafeLocalFile(rel, baseFull, basePrefix, out var fullPath))
                {
                    uri = new Uri(fullPath, UriKind.Absolute);
                    return true;
                }
            }
            return false;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    static IEnumerable<string> EnumerateRelativeLinkCandidates(string cleaned)
    {
        var unescapedLiteral = MdAssetCleaner.UnescapePercentSafe(cleaned);
        if (unescapedLiteral.Length > 0)
            yield return unescapedLiteral;

        var stripped = MdAssetCleaner.StripQueryAndFragment(cleaned, useLastHash: false);
        if (stripped.Length > 0)
        {
            var unescapedStripped = MdAssetCleaner.UnescapePercentSafe(stripped);
            if (!string.Equals(unescapedStripped, unescapedLiteral, StringComparison.Ordinal))
                yield return unescapedStripped;
        }

        if (cleaned.IndexOf('#') != cleaned.LastIndexOf('#'))
        {
            var strippedLast = MdAssetCleaner.StripQueryAndFragment(cleaned, useLastHash: true);
            if (strippedLast.Length > 0)
            {
                var unescapedLast = MdAssetCleaner.UnescapePercentSafe(strippedLast);
                if (!string.Equals(unescapedLast, unescapedLiteral, StringComparison.Ordinal))
                    yield return unescapedLast;
            }
        }
    }

    static bool TryResolveSafeLocalFile(string rel, string baseFull, string basePrefix, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(rel)) return false;
        foreach (var ch in rel)
        {
            if (ch < ' ' || ch == ':') return false; // 拦截解码出的控制字符、盘符与 NTFS ADS (:)
        }
        if (rel[0] == '/' || rel[0] == '\\' || rel[^1] == '.' || rel[^1] == ' ' || Path.IsPathRooted(rel))
            return false;
        if (!IsSafeNavigateExtension(Path.GetExtension(rel)))
            return false;

        var full = Path.GetFullPath(Path.Combine(baseFull, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (IsUncPath(full)) return false;
        if (!full.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)) return false;
        if (!IsSafeNavigateExtension(Path.GetExtension(full))) return false;
        if (FsWalk.IsExistingLink(full) || !File.Exists(full)) return false;

        fullPath = full;
        return true;
    }

    static FrameworkElement MakeTable(MdBlock block, string? linkBaseDir = null)
    {
        var rows = block.TableRows ?? Array.Empty<MdTableRow>();
        var cols = Math.Max(1, block.IntParam);
        var grid = new Grid();
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            var row = rows[r];
            bool isFirstRow = r == 0;
            bool isLastRow = r == rows.Count - 1;
            for (int c = 0; c < cols; c++)
            {
                bool isFirstCol = c == 0;
                bool isLastCol = c == cols - 1;
                double tl = isFirstRow && isFirstCol ? 7 : 0;
                double tr = isFirstRow && isLastCol ? 7 : 0;
                double br = isLastRow && isLastCol ? 7 : 0;
                double bl = isLastRow && isFirstCol ? 7 : 0;

                var cell = new Border
                {
                    BorderThickness = new Thickness(0, 0, isLastCol ? 0 : 1, isLastRow ? 0 : 1),
                    CornerRadius = new CornerRadius(tl, tr, br, bl),
                    Padding = PaddingTableCell,
                    Child = MakeText(c < row.Cells.Count ? row.Cells[c] : "", 12,
                        row.IsHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        row.IsHeader ? "TextMain" : "TextBody", linkBaseDir),
                };
                cell.SetResourceReference(Border.BorderBrushProperty, "Line");
                cell.SetResourceReference(Border.BackgroundProperty, row.IsHeader ? "Surface2" : "Card");
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        var frame = new Border
        {
            CornerRadius = Radius8,
            BorderThickness = OneThickness,
            Margin = MarginTable,
            Child = grid,
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        frame.SetResourceReference(Border.BackgroundProperty, "Surface2");
        return frame;
    }

    static FrameworkElement MakeFootnote(string label, string text, string? linkBaseDir = null)
    {
        var grid = new Grid { Margin = MarginFootnote };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var fnLabel = new TextBlock
        {
            Text = label,
            FontSize = 9.5,
            Margin = MarginFootnoteLabel,
            VerticalAlignment = VerticalAlignment.Top,
        };
        fnLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        Grid.SetColumn(fnLabel, 0);

        var bodyTb = MakeText(text, 11.5, FontWeights.Normal, "TextSub", linkBaseDir);
        Grid.SetColumn(bodyTb, 1);

        grid.Children.Add(fnLabel);
        grid.Children.Add(bodyTb);
        return grid;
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
            BorderThickness = OneThickness,
            Padding = PaddingMath,
            Margin = MarginImage,
            Child = tb,
        };
        bd.SetResourceReference(Border.BackgroundProperty, "Surface2");
        bd.SetResourceReference(Border.BorderBrushProperty, "Line");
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

    static FrameworkElement MakeQuote(string text, string? linkBaseDir = null)
    {
        var tb = MakeText(text.Length == 0 ? " " : text, 12.5, FontWeights.Normal, "TextSub", linkBaseDir);
        var bd = new Border
        {
            BorderThickness = QuoteBorderThickness,
            CornerRadius = Radius6,
            Padding = PaddingQuote,
            Margin = MarginQuote,
            Child = tb,
        };
        bd.SetResourceReference(Border.BorderBrushProperty, "Accent");
        bd.SetResourceReference(Border.BackgroundProperty, "Surface2");
        return bd;
    }

    static FrameworkElement MakeTask(MdBlock block, string? linkBaseDir = null, Action<MdBlock, bool>? onTaskToggle = null)
    {
        bool done = block.IntParam != 0;
        var box = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = Radius4,
            BorderThickness = TaskBoxBorderThickness,
            Margin = MarginTaskBox,
            VerticalAlignment = VerticalAlignment.Top,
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
                // 标记为勾选符号：不计入纯文本口径，搜索高亮定位时跳过
                Tag = TaskCheckGlyphTag,
            };
            check.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            box.Child = check;
        }
        else if (onTaskToggle != null)
        {
            // 透明背景使空心复选框整个 14x14 内部均可命中点击
            box.Background = Brushes.Transparent;
        }

        if (onTaskToggle != null)
        {
            box.Cursor = Cursors.Hand;
            box.ToolTip = Loc.Get("Md.ToggleTask");
            AutomationProperties.SetName(box, Loc.Get("Md.ToggleTask"));
            box.MouseEnter += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Accent");
            box.MouseLeave += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, done ? "Accent" : "TrackOff");
            box.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                onTaskToggle(block, !done);
            };
        }

        var label = MakeText(block.Text, 12.5, FontWeights.Normal, done ? "TextFaint" : "TextBody", linkBaseDir);
        if (done)
            label.TextDecorations = TextDecorations.Strikethrough;
        var margin = block.Depth > 0 ? new Thickness(2 + block.Depth * 16, 2, 0, 2) : MarginTask;
        var grid = new Grid { Margin = margin };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(box, 0);
        Grid.SetColumn(label, 1);
        grid.Children.Add(box);
        grid.Children.Add(label);
        return grid;
    }

    /// <summary>
    /// 标题块 TextBlock 子类：在保持单一 TextBlock 实例（兼容虚拟化划词选区、查找偏移与既有单测类型契约）的同时，
    /// 为 H1 / H2 自绘底部 1px Line 细分割线。
    /// </summary>
    public sealed class MdHeadingTextBlock : TextBlock
    {
        readonly DrawingVisual _ruleVisual = new();
        bool _ruleAttached;

        public static readonly DependencyProperty BottomRuleBrushProperty = DependencyProperty.Register(
            nameof(BottomRuleBrush), typeof(Brush), typeof(MdHeadingTextBlock),
            new FrameworkPropertyMetadata(null, (d, _) => ((MdHeadingTextBlock)d).RenderBottomRule()));

        public Brush? BottomRuleBrush
        {
            get => (Brush?)GetValue(BottomRuleBrushProperty);
            set => SetValue(BottomRuleBrushProperty, value);
        }

        bool _hasBottomRule;
        public bool HasBottomRule
        {
            get => _hasBottomRule;
            init
            {
                _hasBottomRule = value;
                EnsureRuleAttached();
            }
        }

        public MdHeadingTextBlock()
        {
            SizeChanged += (_, _) => RenderBottomRule();
        }

        void EnsureRuleAttached()
        {
            if (_ruleAttached || !_hasBottomRule) return;
            _ruleAttached = true;
            AddVisualChild(_ruleVisual);
        }

        protected override int VisualChildrenCount => base.VisualChildrenCount + (_ruleAttached ? 1 : 0);

        protected override Visual GetVisualChild(int index)
        {
            int baseCount = base.VisualChildrenCount;
            if (_ruleAttached && index == baseCount)
                return _ruleVisual;
            return base.GetVisualChild(index);
        }

        void RenderBottomRule()
        {
            if (!_hasBottomRule) return;
            EnsureRuleAttached();
            double w = ActualWidth;
            double h = ActualHeight;
            using var dc = _ruleVisual.RenderOpen();
            if (BottomRuleBrush != null && w > 0 && h > 1)
            {
                dc.DrawRectangle(BottomRuleBrush, null, new Rect(0, h - 1, w, 1));
            }
        }
    }

    /// <summary>标题块：Tag 记层级（int），笔记工具的大纲侧栏靠它识别与跳转</summary>
    static TextBlock MakeHeading(string text, double size, int level, string? linkBaseDir = null)
    {
        bool hasRule = level <= 2;
        var margin = level switch
        {
            1 => new Thickness(0, 10, 0, 7),
            2 => new Thickness(0, 8, 0, 6),
            3 => new Thickness(0, 6, 0, 3),
            4 => new Thickness(0, 5, 0, 2.5),
            _ => new Thickness(0, 4, 0, 2),
        };
        var padding = level switch
        {
            1 => new Thickness(0, 0, 0, 6),
            2 => new Thickness(0, 0, 0, 5),
            _ => ZeroThickness,
        };
        var tb = new MdHeadingTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            Margin = margin,
            Padding = padding,
            Tag = level,
            HasBottomRule = hasRule,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        if (hasRule)
            tb.SetResourceReference(MdHeadingTextBlock.BottomRuleBrushProperty, "Line");
        FillInlines(tb, text, linkBaseDir);
        return tb;
    }

    static TextBlock MakeText(string text, double size, FontWeight weight, string brushKey, string? linkBaseDir = null)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            FontWeight = weight,
            Margin = MarginText,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        FillInlines(tb, text, linkBaseDir);
        return tb;
    }

    /// <summary>
    /// 零 TextBlock 的轻量矢量文本绘制图元（用于代码块顶栏语言名与复制胶囊按钮）：
    /// 避免在代码块视觉树中引入额外 TextBlock 干扰 MdPreviewSelection 的跨段划词复制与搜索高亮偏移。
    /// </summary>
    sealed class CodeCopyGlyph : FrameworkElement
    {
        static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");

        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(object), typeof(CodeCopyGlyph),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
            nameof(Foreground), typeof(Brush), typeof(CodeCopyGlyph),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ShowCopyIconProperty = DependencyProperty.Register(
            nameof(ShowCopyIcon), typeof(bool), typeof(CodeCopyGlyph),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public object? Text
        {
            get => GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        public string DisplayText => Text?.ToString() ?? "";

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public bool ShowCopyIcon
        {
            get => (bool)GetValue(ShowCopyIconProperty);
            set => SetValue(ShowCopyIconProperty, value);
        }

        public FontFamily? CustomFontFamily { get; init; }
        public double FontSize { get; init; } = 11.0;

        (FormattedText? IconFt, FormattedText LabelFt) BuildFormattedTexts()
        {
            var str = DisplayText;
            double ppd = 1.0;
            try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; }
            catch { }

            var fg = Foreground ?? Brushes.Gray;
            var font = CustomFontFamily ?? UiFont;
            var labelFt = new FormattedText(
                str,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(font, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
                FontSize,
                fg,
                ppd);

            if (!ShowCopyIcon || str == "\u2713")
                return (null, labelFt);

            var iconFt = new FormattedText(
                "\uE8C8",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(FluentIconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                11.0,
                fg,
                ppd);
            return (iconFt, labelFt);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var (iconFt, labelFt) = BuildFormattedTexts();
            if (iconFt == null)
                return new Size(Math.Ceiling(labelFt.Width), Math.Ceiling(labelFt.Height));
            double w = iconFt.Width + 5 + labelFt.Width;
            double h = Math.Max(iconFt.Height, labelFt.Height);
            return new Size(Math.Ceiling(w), Math.Ceiling(h));
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var (iconFt, labelFt) = BuildFormattedTexts();
            if (iconFt == null)
            {
                double x = Math.Max(0, (ActualWidth - labelFt.Width) / 2);
                double y = Math.Max(0, (ActualHeight - labelFt.Height) / 2);
                drawingContext.DrawText(labelFt, new Point(x, y));
                return;
            }

            double totalW = iconFt.Width + 5 + labelFt.Width;
            double startX = Math.Max(0, (ActualWidth - totalW) / 2);
            double iconY = Math.Max(0, (ActualHeight - iconFt.Height) / 2);
            double labelY = Math.Max(0, (ActualHeight - labelFt.Height) / 2);
            drawingContext.DrawText(iconFt, new Point(startX, iconY));
            drawingContext.DrawText(labelFt, new Point(startX + iconFt.Width + 5, labelY));
        }
    }

    static ControlTemplate GetCodeCopyBtnTemplate()
    {
        if (_codeCopyBtnTemplate != null) return _codeCopyBtnTemplate;

        var tpl = new ControlTemplate(typeof(Button));
        var bdFactory = new FrameworkElementFactory(typeof(Border), "Bd");
        bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bdFactory.SetValue(Border.PaddingProperty, new Thickness(8, 2.5, 8, 2.5));
        bdFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        bdFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bdFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));

        var glyphFactory = new FrameworkElementFactory(typeof(CodeCopyGlyph));
        glyphFactory.SetValue(CodeCopyGlyph.ShowCopyIconProperty, true);
        glyphFactory.SetBinding(CodeCopyGlyph.TextProperty, new System.Windows.Data.Binding(nameof(ContentControl.Content))
        {
            RelativeSource = RelativeSource.TemplatedParent,
        });
        glyphFactory.SetBinding(CodeCopyGlyph.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = RelativeSource.TemplatedParent,
        });
        bdFactory.AppendChild(glyphFactory);
        tpl.VisualTree = bdFactory;
        tpl.Seal();
        _codeCopyBtnTemplate = tpl;
        return _codeCopyBtnTemplate;
    }

    static Button MakeCodeCopyButton(string code, Border hostBorder)
    {
        var copyLabel = Loc.Get("Md.Copy");
        var copyTip = Loc.Get("Md.CopyCode");
        var btn = new Button
        {
            Tag = CodeCopyButtonTag,
            Content = copyLabel,
            ToolTip = copyTip,
            Cursor = Cursors.Hand,
            Focusable = false,
            IsTabStop = false,
            Opacity = 0,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Template = GetCodeCopyBtnTemplate(),
        };
        AutomationProperties.SetName(btn, copyTip);
        btn.SetResourceReference(Control.BackgroundProperty, "Card");
        btn.SetResourceReference(Control.BorderBrushProperty, "Line");
        btn.SetResourceReference(Control.ForegroundProperty, "Accent");

        bool showingCopied = false;
        DispatcherTimer? resetTimer = null;

        btn.MouseEnter += (_, _) => btn.SetResourceReference(Control.BackgroundProperty, "HoverBg");
        btn.MouseLeave += (_, _) => btn.SetResourceReference(Control.BackgroundProperty, "Card");

        hostBorder.MouseEnter += (_, _) => btn.Opacity = 1;
        hostBorder.MouseLeave += (_, _) =>
        {
            if (!showingCopied) btn.Opacity = 0;
        };

        btn.Click += (_, e) =>
        {
            e.Handled = true;
            try
            {
                Clipboard.SetDataObject(code ?? "", true);
            }
            catch
            {
                try { Clipboard.SetText(code ?? ""); }
                catch (Exception ex)
                {
                    AppLog.Warn("MarkdownCopyCode", "Failed to copy code block to clipboard", ex);
                    return;
                }
            }

            showingCopied = true;
            btn.Content = "\u2713";
            btn.ToolTip = Loc.Get("Md.Copied");
            btn.SetResourceReference(Control.ForegroundProperty, "Success");
            btn.Opacity = 1;

            resetTimer?.Stop();
            resetTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            resetTimer.Tick += ResetTick;
            resetTimer.Start();

            void ResetTick(object? s, EventArgs args)
            {
                resetTimer.Stop();
                resetTimer.Tick -= ResetTick;
                showingCopied = false;
                btn.Content = Loc.Get("Md.Copy");
                btn.ToolTip = Loc.Get("Md.CopyCode");
                btn.SetResourceReference(Control.ForegroundProperty, "Accent");
                btn.Opacity = hostBorder.IsMouseOver ? 1 : 0;
            }
        };

        return btn;
    }

    static Border MakeCode(string code, string? language = null)
    {
        var tb = new TextBlock
        {
            Text = code,
            FontFamily = Mono,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");

        var bd = new Border
        {
            CornerRadius = Radius8,
            BorderThickness = OneThickness,
            Padding = ZeroThickness,
            Margin = MarginCode,
        };
        bd.SetResourceReference(Border.BackgroundProperty, "Surface2");
        bd.SetResourceReference(Border.BorderBrushProperty, "Line");

        var copyBtn = MakeCodeCopyButton(code, bd);
        DockPanel.SetDock(copyBtn, Dock.Right);

        var langText = string.IsNullOrWhiteSpace(language) ? "code" : language.Trim();
        var langGlyph = new CodeCopyGlyph
        {
            Tag = CodeLangLabelTag,
            Text = langText,
            CustomFontFamily = Mono,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        langGlyph.SetResourceReference(CodeCopyGlyph.ForegroundProperty, "TextSub");

        var headerRow = new DockPanel { LastChildFill = true };
        headerRow.Children.Add(copyBtn);
        headerRow.Children.Add(langGlyph);

        var headerBar = new Border
        {
            Tag = CodeHeaderBarTag,
            Padding = PaddingCodeHeader,
            BorderThickness = HeaderBottomDividerThickness,
            Child = headerRow,
        };
        headerBar.SetResourceReference(Border.BorderBrushProperty, "Line");

        var sv = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            Focusable = false,
            Template = GetCodeScrollTemplate(),
            Tag = headerBar,
            Content = tb,
        };
        sv.PreviewMouseWheel += CodeScroll_PreviewMouseWheel;
        bd.Child = sv;
        return bd;
    }

    static FrameworkElement MakeImage(string alt, string file, Func<string, string?> resolver)
    {
        var path = MdExport.ResolveExportImage(file, resolver);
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

    static void FillInlines(TextBlock tb, string text, string? linkBaseDir = null)
    {
        var pos = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > pos)
                tb.Inlines.Add(new Run(text[pos..m.Index]));
            var tok = m.Value;
            if (tok.StartsWith('`'))
            {
                int ticks = CountLeadingInlineTicks(tok);
                var r = new Run(tok[ticks..^ticks]) { FontFamily = Mono };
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
                // 白名单见 TryGetSafeNavigateUri：仅绝对的 http/https/mailto，
                // 或基目录下已存在的安全白名单普通文件（生成 file 绝对 URI）；其余一律降级为纯文本
                if (inner.Success && TryGetSafeNavigateUri(inner.Groups[2].Value, linkBaseDir, out var uri))
                {
                    var link = new Hyperlink(new Run(inner.Groups[1].Value)) { NavigateUri = uri };
                    link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    link.RequestNavigate += (sender, e) =>
                    {
                        e.Handled = true;
                        if (FindLinkNavigateCallback(sender as DependencyObject) is { } customHandler &&
                            customHandler(e.Uri))
                        {
                            return;
                        }
                        if (!IsAllowedShellExecuteUri(e.Uri))
                            return;
                        try { Process.Start(new ProcessStartInfo(e.Uri.ToString()) { UseShellExecute = true }); }
                        catch (Exception ex) { AppLog.Warn("MarkdownOpenLink", $"Failed to open link {e.Uri}", ex); }
                    };
                    linkInline = link;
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

    static bool IsAllowedShellExecuteUri(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri) return false;
        if (uri.Scheme == Uri.UriSchemeHttp ||
            uri.Scheme == Uri.UriSchemeHttps ||
            uri.Scheme == Uri.UriSchemeMailto)
            return true;
        if (uri.Scheme == Uri.UriSchemeFile)
            return !uri.IsUnc && IsSafeNavigateExtension(Path.GetExtension(uri.LocalPath));
        return false;
    }

    static Func<Uri, bool>? FindLinkNavigateCallback(DependencyObject? start)
    {
        var cur = start;
        while (cur != null)
        {
            if (cur.GetValue(LinkNavigateCallbackProperty) is Func<Uri, bool> cb)
                return cb;
            cur = (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : null) ?? LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }
}
