using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

/// <summary>
/// 发布前（v1.1.0）缺陷修复回归测试：Markdown 引擎组
/// （MarkdownLite / MdExport / MdPreviewSelection / MdBlockHost）。
/// </summary>
public class Fix1130MdEngineTests
{
    static object? InvokeNonPublic(object target, string name, params object?[] args)
    {
        const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        var candidates = target.GetType().GetMethods(Flags).Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1
            ? candidates[0]
            : candidates.First(m => m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    static T GetField<T>(object target, string name)
    {
        var f = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (T)f.GetValue(target)!;
    }

    static bool TrySetField(object target, string name, object? value)
    {
        var f = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) return false;
        f.SetValue(target, value);
        return true;
    }

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var sub in FindVisualChildren<T>(child)) yield return sub;
        }
    }

    static string GetText(TextBlock tb) => new TextRange(tb.ContentStart, tb.ContentEnd).Text;

    // ---------- 修复项 1：链接安全（预览相对 URI / 导出控制字符绕过） ----------

    [Fact]
    public void Preview_Links_OnlyHttpHttpsMailtoClickable_UnsafeTargetsDegradeToPlainText()
    {
        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            Theme.Apply(Theme.Light);
            var host = new StackPanel();
            // \t 混排：IsSafeUri 若在解析前不拒绝控制字符，"java\tscript:" 会被当作相对 URI 放行
            var md = "[js](java\tscript:alert(1))\n\n[exe](calc.exe)\n\n[file](somefile.txt)\n\n" +
                     "[web](https://example.com)\n\n[page](http://example.com/a)\n\n" +
                     "[mail](mailto:a@b.c)\n\n[bad](javascript:alert(1))";
            MarkdownLite.Render(host, md, _ => null);
            WpfStaHost.Pump();

            var links = FindVisualChildren<TextBlock>(host)
                .SelectMany(tb => tb.Inlines.OfType<Hyperlink>()).ToList();

            // 仅绝对的 http / https / mailto 保持可点击
            Assert.Equal(3, links.Count);
            Assert.All(links, l => Assert.True(
                l.NavigateUri.Scheme == Uri.UriSchemeHttp ||
                l.NavigateUri.Scheme == Uri.UriSchemeHttps ||
                l.NavigateUri.Scheme == Uri.UriSchemeMailto,
                $"unexpected scheme: {l.NavigateUri}"));
            Assert.Contains(links, l => l.NavigateUri.ToString() == "https://example.com/");
            Assert.Contains(links, l => l.NavigateUri.ToString() == "http://example.com/a");
            Assert.Contains(links, l => l.NavigateUri.ToString() == "mailto:a@b.c");

            // 含控制字符的协议、相对目标、file/javascript 等字面量一律降级为原文（不可点击）
            var allText = string.Join("\n", FindVisualChildren<TextBlock>(host).Select(GetText));
            Assert.Contains("java\tscript:alert(1)", allText);
            Assert.Contains("[exe](calc.exe)", allText);
            Assert.Contains("[file](somefile.txt)", allText);
            Assert.Contains("[bad](javascript:alert(1))", allText);
        });
    }

    [Fact]
    public void Preview_LinkBaseDir_RelativeLinkResolvesOnlyForExistingFile()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        Directory.CreateDirectory(docDir);
        File.WriteAllText(Path.Combine(docDir, "note.txt"), "hello");

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 900, Height = 600, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                var previewList = (ItemsControl)view.FindName("PreviewList")!;
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                // [tab] 目标含控制字符：解析前即被拒绝（否则会当作相对路径去基目录解析）
                editor.Text = "[doc](note.txt)\n\n[nope](missing.txt)\n\n[tab](ja\tva.txt)";
                // 模拟宿主视图（由笔记视图负责）把当前文档所在目录挂到 PreviewList 上
                previewList.SetValue(MarkdownLite.LinkBaseDirProperty, docDir);
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();

                var links = FindVisualChildren<TextBlock>(previewList)
                    .SelectMany(tb => tb.Inlines.OfType<Hyperlink>()).ToList();

                // 仅基目录下已存在的普通文件成为可点击的 file 绝对 URI
                var link = Assert.Single(links);
                Assert.Equal(new Uri(Path.Combine(docDir, "note.txt"), UriKind.Absolute), link.NavigateUri);
                Assert.True(link.NavigateUri.IsAbsoluteUri && link.NavigateUri.Scheme == Uri.UriSchemeFile);

                // 不存在的相对目标与含控制字符的目标降级为原文
                var allText = string.Join("\n", FindVisualChildren<TextBlock>(previewList).Select(GetText));
                Assert.Contains("[nope](missing.txt)", allText);
                Assert.Contains("[tab](ja\tva.txt)", allText);
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void Preview_LinkBaseDir_RejectsRootedUncAndParentEscape_OnlyInBaseDirClickable()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var sibling = sb.PathInData("notes2"); // 与基目录同前缀的兄弟目录：前缀比较必须带分隔符
        Directory.CreateDirectory(docDir);
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(docDir, "note.txt"), "hello");
        File.WriteAllText(Path.Combine(sibling, "secret.txt"), "sibling");

        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            var host = new StackPanel();
            // 根相对路径（Path.Combine 会丢弃基目录）、.. 越界、无协议 UNC、同名前缀兄弟目录：都越出笔记目录
            var md = "[a](/Windows/System32/calc.exe)\n\n[b](../../../../../../../../Windows/System32/calc.exe)\n\n" +
                     @"[c](\\127.0.0.1\nonexistent-share\a.md)" + "\n\n[d](../notes2/secret.txt)\n\n[e](note.txt)";
            foreach (var block in MarkdownLite.Parse(md).Blocks)
                host.Children.Add(MarkdownLite.CreateElement(block, _ => null, docDir));

            var links = FindVisualChildren<TextBlock>(host)
                .SelectMany(tb => tb.Inlines.OfType<Hyperlink>()).ToList();
            // 只有基目录内已存在的普通文件可点击
            var link = Assert.Single(links);
            Assert.Equal(new Uri(Path.Combine(docDir, "note.txt"), UriKind.Absolute), link.NavigateUri);

            var allText = string.Join("\n", FindVisualChildren<TextBlock>(host).Select(GetText));
            Assert.Contains("[a](/Windows/System32/calc.exe)", allText);
            Assert.Contains("](../../../../../../../../Windows/System32/calc.exe)", allText);
            Assert.Contains(@"[c](\\127.0.0.1\nonexistent-share\a.md)", allText);
            Assert.Contains("[d](../notes2/secret.txt)", allText);
        });
    }

    [Fact]
    public void Export_HtmlHref_RejectsControlCharObfuscatedSchemes()
    {
        var md = "[点此查看](java\tscript:alert(1))\n\n[cr](java\rscript:x)\n\n[ok](https://example.com)";
        var html = MdExport.ToHtml(md, _ => null, "t", darkTheme: false);

        Assert.DoesNotContain("href=\"java", html, StringComparison.OrdinalIgnoreCase);
        // 唯一可点击的链接是合法的 https；被过滤的链接降级为原文
        Assert.Contains("<a href=\"https://example.com\"", html);
        Assert.Contains("java\tscript:alert(1)", html);
        Assert.Contains("java\rscript:x", html);
    }

    // ---------- 修复项 2：虚拟化滚动后选区失效，绝不复制无关块 ----------

    [Fact]
    public void Preview_Selection_StaleAfterVirtualizedScroll_IsClearedNotCopied()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("long.md");
        var text = new StringBuilder();
        for (int i = 0; i < 4000; i++)
            text.AppendLine($"段落{i:D4}唯一内容词填充");
        File.WriteAllText(path, text.ToString(), MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 900, Height = 650, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                InvokeNonPublic(view, "LoadFile", path, null);
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();

                var sel = GetField<MdPreviewSelection>(view, "_selection");
                InvokeNonPublic(sel, "RefreshVisualTree");
                var snapshot = GetField<List<TextBlock>>(sel, "_textBlocks");
                Assert.True(snapshot.Count >= 6, $"realized text blocks: {snapshot.Count}");

                // 在当前快照内记录块 2..5 的选区（含修复版使用的 TextBlock/DataContext 字段，旧版字段忽略缺失）
                var anchorTb = snapshot[2];
                var activeTb = snapshot[5];
                Assert.Contains("段落0002", GetText(anchorTb));
                Assert.Contains("段落0005", GetText(activeTb));
                TrySetField(sel, "_anchorIdx", 2);
                TrySetField(sel, "_anchorPtr", anchorTb.ContentStart);
                TrySetField(sel, "_activeIdx", 5);
                TrySetField(sel, "_activePtr", activeTb.ContentEnd);
                TrySetField(sel, "_anchorTb", anchorTb);
                TrySetField(sel, "_anchorBlock", anchorTb.DataContext);
                TrySetField(sel, "_activeTb", activeTb);
                TrySetField(sel, "_activeBlock", activeTb.DataContext);

                // 滚动前：复制结果就是所选块
                var before = sel.GetSelectedText();
                Assert.Contains("段落0002", before);
                Assert.Contains("段落0005", before);
                Assert.DoesNotContain("段落0010", before);

                // 分步滚动（模拟真实滚轮），每步泵一次消息让虚拟化面板回收/重建容器
                var previewHost = GetField<ScrollViewer>(view, "_previewHost");
                Assert.NotNull(previewHost);
                double target = 0;
                for (int step = 0; step < 12; step++)
                {
                    target = Math.Min(target + 7000, previewHost!.ExtentHeight);
                    previewHost.ScrollToVerticalOffset(target);
                    WpfStaHost.Pump();
                    InvokeNonPublic(sel, "RefreshVisualTree");
                }
                WpfStaHost.Pump();

                // 修复后：失效选区必须被清空，不能把旧索引/旧指针套到新快照上复制无关文本
                Assert.False(sel.HasSelection, "stale selection must be invalidated after virtualized scroll");
                Assert.Equal("", sel.GetSelectedText());
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    // ---------- 修复项 3：行内语法侧翼规则（$ 公式 / 单星斜体 / == 高亮保持现状） ----------

    [Fact]
    public void Inline_Flanking_MathAndLooseStar_DoNotMisfire()
    {
        // 行为确认（主控指示：先实测再改）：带空隙的 $…$ 与 *…* 不应构成行内语法
        Assert.Equal("会员 $5，运费 $2", MarkdownLite.StripInlineSyntax("会员 $5，运费 $2"));
        Assert.Equal("a * b * c", MarkdownLite.StripInlineSyntax("a * b * c"));
        // 合法形态不受影响
        Assert.Equal("重点", MarkdownLite.StripInlineSyntax("*重点*"));
        Assert.Equal("E=mc^2", MarkdownLite.StripInlineSyntax("$E=mc^2$"));
        // == 高亮保持现状：内容两侧允许空格
        Assert.Equal("x  y  z", MarkdownLite.StripInlineSyntax("x == y == z"));
    }

    [Fact]
    public void Inline_Flanking_RenderPaths_AgreeOnStarAndMath()
    {
        var md = "会员 $5，运费 $2 与 a * b * c 与 x == y == z\n\n*重点* 与 $a+b$";
        var html = MdExport.ToHtml(md, _ => null, "t", darkTheme: false);
        // 带空隙的 $…$ 不当公式、带空隙的 *…* 不当斜体（首段原文原样呈现）
        Assert.DoesNotContain("<span class=\"math-inline\">5，运费</span>", html);
        Assert.DoesNotContain("<em> b </em>", html, StringComparison.Ordinal);
        Assert.Contains("<p>会员 $5，运费 $2 与 a * b * c 与 x <mark>", html);
        // 合法形态仍然生效；== 高亮按现状保留
        Assert.Contains("<span class=\"math-inline\">a+b</span>", html);
        Assert.Contains("<em>重点</em>", html);
        Assert.Contains("<mark> y </mark>", html);

        // 实现一致性：StripInlineSyntax 与 GetBlockPlainText（预览搜索口径）不吞标记（== 高亮标记仍按现状剥除）
        var doc = MarkdownLite.Parse(md);
        Assert.Equal("会员 $5，运费 $2 与 a * b * c 与 x  y  z", MarkdownLite.GetBlockPlainText(doc.Blocks[0]));
        Assert.Equal("重点 与 a+b", MarkdownLite.GetBlockPlainText(doc.Blocks[^1]));
    }

    // ---------- 修复项 4：导出/打印仅内嵌图片白名单内的文件且有大小上限 ----------

    [Fact]
    public void Export_Print_EmbedOnlyWhitelistedImagesWithinSizeCap()
    {
        using var sb = new SandboxScope();
        var dir = sb.PathInData("imgs");
        Directory.CreateDirectory(dir);
        var okPng = Path.Combine(dir, "ok.png");
        var bigPng = Path.Combine(dir, "big.png");
        var zip = Path.Combine(dir, "secret.zip");
        var txt = Path.Combine(dir, "doc.txt");
        File.WriteAllBytes(okPng, CreatePngBytes(8, 8));
        File.WriteAllBytes(bigPng, new byte[8 * 1024 * 1024 + 1]); // 超出 8MB 上限 1 字节
        File.WriteAllBytes(zip, [1, 2, 3, 4]);
        File.WriteAllBytes(txt, "plain"u8.ToArray());

        string? Resolver(string name) => Path.Combine(dir, name);

        var md = $"![a]({okPng})\n\n![b]({bigPng})\n\n![c]({zip})\n\n![d]({txt})";
        var html = MdExport.ToHtml(md, Resolver, "t", darkTheme: false);
        // 仅白名单内且不超上限的图片内嵌
        Assert.Contains("data:image/png;base64,", html);
        // 超限/类型不符一律降级为缺图占位，绝不整文件 Base64 内嵌
        Assert.Equal(3, html.Split(Loc.Get("ImageNotEmbedded")).Length - 1);
        Assert.DoesNotContain("application/octet-stream", html);
        Assert.DoesNotContain("secret.zip", html);

        // 打印路径同样受限：仅 1 张真图，其余为缺图占位段落
        WpfStaHost.Run(() =>
        {
            var flow = MdExport.BuildFlowDocument(md, Resolver);
            int images = 0, placeholders = 0;
            foreach (var blk in flow.Blocks)
            {
                if (blk is BlockUIContainer bic && bic.Child is System.Windows.Controls.Image) images++;
                if (blk is Paragraph p)
                {
                    var text = new TextRange(p.ContentStart, p.ContentEnd).Text;
                    if (text.Contains(Loc.Get("ImageNotEmbedded"))) placeholders++;
                }
            }
            Assert.Equal(1, images);
            Assert.Equal(3, placeholders);
        });
    }

    static byte[] CreatePngBytes(int w, int h)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(
            w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, new byte[w * h * 3], w * 3);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // ---------- 修复项 5：空围栏在文件尾与文件中部产出一致 ----------

    [Fact]
    public void Parse_EmptyFence_AtEof_ProducesSameBlockAsMidClosed()
    {
        // 中途闭合的空围栏：一个空 Code 块（现状即如此）
        var mid = MarkdownLite.Parse("```\n```");
        var midBlock = Assert.Single(mid.Blocks);
        Assert.Equal(MdBlockKind.Code, midBlock.Kind);
        Assert.Equal("", midBlock.Text);
        Assert.Equal(0, midBlock.StartLine);
        Assert.Equal(1, midBlock.EndLine);

        // 文件尾未闭合的空围栏：同样产出空 Code 块（修复前产出 EmptyHint，块结构随位置漂移）
        var eof = MarkdownLite.Parse("```");
        var eofBlock = Assert.Single(eof.Blocks);
        Assert.Equal(MdBlockKind.Code, eofBlock.Kind);
        Assert.Equal("", eofBlock.Text);
        Assert.Equal(0, eofBlock.StartLine);
        Assert.Equal(0, eofBlock.EndLine);

        // 未闭合但有内容：与现状一致
        var withText = MarkdownLite.Parse("```\nvar x = 1;");
        var codeBlock = Assert.Single(withText.Blocks);
        Assert.Equal(MdBlockKind.Code, codeBlock.Kind);
        Assert.Equal("var x = 1;", codeBlock.Text);

        // 混合文档：块结构不随空围栏位置漂移，行号单调不减
        var mixed = MarkdownLite.Parse("# 标题\n```\n```\n正文\n```\ncode\n```");
        Assert.Equal(MdBlockKind.Heading, mixed.Blocks[0].Kind);
        Assert.Equal(MdBlockKind.Code, mixed.Blocks[1].Kind);
        Assert.Equal("", mixed.Blocks[1].Text);
        Assert.Equal(MdBlockKind.Paragraph, mixed.Blocks[2].Kind);
        Assert.Equal(MdBlockKind.Code, mixed.Blocks[3].Kind);
        Assert.Equal("code", mixed.Blocks[3].Text);
        for (int i = 1; i < mixed.Blocks.Count; i++)
            Assert.True(mixed.Blocks[i].StartLine >= mixed.Blocks[i - 1].StartLine, $"block {i} line not monotonic");
    }

    // ---------- 修复项 6：AdvanceChars 前进保障与迭代上限 ----------
    // 注：实测 new Run("") 在 WPF 文本树中只产生元素边界符号（无 0 长度文本 run），
    // 旧实现的死循环属潜伏缺陷、无法用公开 API 构造触发；此处锁定跨空 Run/超链接/换行的前进语义与终止性。

    [Fact]
    public void Preview_AdvanceChars_TerminatesAcrossInlineStructures()
    {
        WpfStaHost.Run(() =>
        {
            var tb = new TextBlock();
            tb.Inlines.Add("abc");
            tb.Inlines.Add(new Run(""));
            var link = new Hyperlink(new Run("链接目标")) { NavigateUri = new Uri("https://example.com") };
            tb.Inlines.Add(link);
            tb.Inlines.Add(new LineBreak());
            tb.Inlines.Add("结尾文本");

            var method = typeof(MdPreviewSelection).GetMethod("AdvanceChars",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method);
            var sw = Stopwatch.StartNew();
            // 跨过空 Run 的元素边界、超链接与换行前进 8 个文本字符：必须终止且前进语义不变（元素边界不计数）
            var p8 = (TextPointer?)method!.Invoke(null, new object?[] { tb.ContentStart, 8 });
            Assert.True(sw.ElapsedMilliseconds < 5000, $"AdvanceChars took {sw.ElapsedMilliseconds}ms");
            Assert.NotNull(p8);
            Assert.Equal("abc链接目标" + Environment.NewLine + "结", new TextRange(tb.ContentStart, p8!).Text);

            // 超出文本总长很多倍：必须在时限内终止（既有语义：越过终点返回 null），绝不原地打转挂死 UI 线程
            var swOver = Stopwatch.StartNew();
            var pOver = (TextPointer?)method.Invoke(null, new object?[] { tb.ContentStart, 100000 });
            Assert.True(swOver.ElapsedMilliseconds < 5000, $"overshoot took {swOver.ElapsedMilliseconds}ms");
            Assert.True(pOver == null || pOver.CompareTo(tb.ContentEnd) == 0);
        });
    }

    // ---------- 修复项 7：搜索高亮口径与渲染一致（勾选符号 / Image 块） ----------

    [Fact]
    public void Preview_Highlight_DoneTaskOffsetSkipsGlyph_AndImageBlockDegrades()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("task.md");
        // 块序：[0]=已完成任务（含 ✓）、[1]=未完成任务、[2]=缺失图片
        File.WriteAllText(path, "- [x] 完成接口文档\n- [ ] 待办事项\n![截图](missing123.png)", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 900, Height = 650, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                InvokeNonPublic(view, "LoadFile", path, null);
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();

                var sel = GetField<MdPreviewSelection>(view, "_selection");
                var previewList = (ItemsControl)view.FindName("PreviewList")!;

                // 已完成任务块内搜「接口」（纯文本口径偏移 2）：高亮必须落在「接口」上，
                // 不能被独立 TextBlock 的 ✓（长度 1）左移 2 个偏移
                var container0 = (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(0)!;
                var rect = sel.HighlightBlockRange(container0, 2, 2);
                Assert.NotNull(rect);
                var findTb = GetField<TextBlock>(sel, "_findTb");
                Assert.NotNull(findTb);
                Assert.Contains("完成接口文档", GetText(findTb));
                Assert.DoesNotContain("✓", GetText(findTb));
                var start = (int)GetField<int>(sel, "_findStart");
                var len = (int)GetField<int>(sel, "_findLength");
                Assert.Equal(2, start);
                Assert.Equal(2, len);
                var gp = typeof(MdPreviewSelection).GetMethod("GetPointersByOffset",
                    BindingFlags.NonPublic | BindingFlags.Static);
                Assert.NotNull(gp);
                var tuple = gp!.Invoke(null, new object?[] { findTb, start, len })!;
                var p0 = (TextPointer)tuple.GetType().GetField("Item1")!.GetValue(tuple)!;
                var p1 = (TextPointer)tuple.GetType().GetField("Item2")!.GetValue(tuple)!;
                Assert.Equal("接口", new TextRange(p0, p1).Text);

                // Image 块：纯文本口径是图片名，与渲染内容完全对不上 → 返回 null 走整块滚入视图降级
                var container2 = (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(2)!;
                Assert.NotNull(container2);
                var rectImg = sel.HighlightBlockRange(container2, 9, 1);
                Assert.Null(rectImg);
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void Preview_Highlight_ImageBlockHit_ClearsPreviousHighlight()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("task.md");
        File.WriteAllText(path, "- [x] 完成接口文档\n- [ ] 待办事项\n![截图](missing123.png)", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 900, Height = 650, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                InvokeNonPublic(view, "LoadFile", path, null);
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();

                var sel = GetField<MdPreviewSelection>(view, "_selection");
                var previewList = (ItemsControl)view.FindName("PreviewList")!;

                // 先高亮一个文本命中，再跳到 Image 块的命中：Image 块降级为整块滚入视图，旧高亮不能留在上一个命中上
                var container0 = (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(0)!;
                Assert.NotNull(sel.HighlightBlockRange(container0, 2, 2));
                Assert.NotNull(GetField<TextBlock?>(sel, "_findTb"));

                var container2 = (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(2)!;
                Assert.Null(sel.HighlightBlockRange(container2, 9, 1));
                Assert.Null(GetField<TextBlock?>(sel, "_findTb"));
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void RenderedTextBlocks_Match_GetBlockPlainText_AcrossBlockKinds()
    {
        var md = "- [x] 已完成任务\n- [ ] 未完成任务\n| 列A | 列B |\n| --- | --- |\n| a1 | b1 |\n> 引用内容\n- 列表项\n1. 有序列表\n[^1]: 脚注正文\n普通段落";
        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            Theme.Apply(Theme.Light);
            var host = new StackPanel();
            MarkdownLite.Render(host, md, _ => null);
            var doc = MarkdownLite.Parse(md);
            Assert.Equal(doc.Blocks.Count, host.Children.Count);

            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var block = doc.Blocks[i];
                var tbs = new List<TextBlock>();
                CollectAllTextBlocks(host.Children[i], tbs);
                // 勾选符号不参与纯文本口径（与 MarkdownLite.TaskCheckGlyphTag 保持一致；用字面量锁定契约）
                var renderedSb = new StringBuilder();
                for (int j = 0; j < tbs.Count; j++)
                {
                    if (Equals(tbs[j].Tag, "MdTaskCheckGlyph")) continue;
                    if (renderedSb.Length > 0)
                        renderedSb.Append(AreInSameTableRow(tbs[j - 1], tbs[j]) ? '\t' : '\n');
                    renderedSb.Append(GetText(tbs[j]));
                }
                var rendered = renderedSb.ToString();
                var plain = MarkdownLite.GetBlockPlainText(block);

                if (block.Kind == MdBlockKind.Footnote)
                {
                    // 脚注：标签与正文之间的分隔（渲染为换行、口径为空格）长度一致
                    Assert.True(plain.Length == rendered.Length,
                        $"footnote len mismatch: plain={plain.Length} rendered={rendered.Length}");
                }
                else
                {
                    Assert.Equal(plain, rendered);
                }
            }
        });
    }

    [Fact]
    public void RenderedTextBlocks_Match_GetBlockPlainText_WhenLinkBaseDirIsSet()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        Directory.CreateDirectory(docDir);
        File.WriteAllText(Path.Combine(docDir, "note.txt"), "hello");
        // 可点击（基目录下存在）/ 不可点击（不存在）的相对链接 + 绝对链接混排：纯文本口径必须与渲染一致
        var md = "[doc](note.txt) and [missing](nope.txt) then [web](https://example.com) end\n> [doc](note.txt) quote\n- [doc](note.txt) item";

        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            Theme.Apply(Theme.Light);
            var doc = MarkdownLite.Parse(md);
            foreach (var block in doc.Blocks)
            {
                var el = MarkdownLite.CreateElement(block, _ => null, docDir);
                var tbs = new List<TextBlock>();
                CollectAllTextBlocks(el, tbs);
                // 按 Inline 递归收集 Run 文本（TextRange.Text 会丢掉位于 TextBlock 开头的 Hyperlink 文本，不能用来量渲染结果）
                var rendered = string.Join("\n", tbs.Select(InlineText));
                Assert.Equal(rendered, MarkdownLite.GetBlockPlainText(block, docDir));
                if (block.Kind is not (MdBlockKind.UnorderedList or MdBlockKind.OrderedList))
                    Assert.Equal(rendered, MarkdownLite.StripInlineSyntax(block.Text, docDir)); // 列表块的项目符号前缀不在 StripInlineSyntax 口径里
                // 不传基目录仍是旧口径（相对链接按原文保留）：调用方必须传与渲染相同的基目录
                Assert.Contains("[doc](note.txt)", MarkdownLite.GetBlockPlainText(block));
            }
            Assert.Equal("doc and [missing](nope.txt) then web end", MarkdownLite.GetBlockPlainText(doc.Blocks[0], docDir));
        });
    }

    [Fact]
    public void Preview_Highlight_BlockStartingWithClickableLink_MeasuresFullLength()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        Directory.CreateDirectory(docDir);
        File.WriteAllText(Path.Combine(docDir, "note.txt"), "hello");
        // 表格首格以可点击链接开头：若用 TextRange.Text 量长度会短 1 个字符（"d" 被丢掉），
        // 偏移 5 的 "target" 就会落到第二格的第 1 个字符上
        var path = Path.Combine(docDir, "table.md");
        File.WriteAllText(path, "| [d](note.txt) xy | target |\n| --- | --- |\n| z | w |", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 900, Height = 650, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                InvokeNonPublic(view, "LoadFile", path, null);
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();

                var sel = GetField<MdPreviewSelection>(view, "_selection");
                var previewList = (ItemsControl)view.FindName("PreviewList")!;
                var doc = GetField<MdDocument>(view, "_doc");
                var plain = MarkdownLite.GetBlockPlainText(doc.Blocks[0], docDir);
                Assert.Equal("d xy\ttarget\nz\tw", plain);
                Assert.Equal(5, plain.IndexOf("target", StringComparison.Ordinal));

                var container0 = (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(0)!;
                sel.HighlightBlockRange(container0, 5, "target".Length);
                var findTb = GetField<TextBlock?>(sel, "_findTb");
                Assert.NotNull(findTb);
                Assert.Equal("target", GetText(findTb!));
                Assert.Equal(0, GetField<int>(sel, "_findStart"));
                Assert.Equal("target".Length, GetField<int>(sel, "_findLength"));
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    static string InlineText(TextBlock tb) => string.Concat(tb.Inlines.Select(InlineTextOf));

    static string InlineTextOf(Inline inline) => inline switch
    {
        Run r => r.Text,
        LineBreak => "\n",
        Span s => string.Concat(s.Inlines.Select(InlineTextOf)),
        _ => "",
    };

    [Fact]
    public void MdBlockHost_Rerenders_WhenLinkBaseDirChanges()
    {
        using var sb = new SandboxScope();
        var dirA = sb.PathInData("a");
        var dirB = sb.PathInData("b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        File.WriteAllText(Path.Combine(dirA, "note.txt"), "hello");

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 900, Height = 600, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                var previewList = (ItemsControl)view.FindName("PreviewList")!;
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                editor.Text = "[doc](note.txt)";
                previewList.SetValue(MarkdownLite.LinkBaseDirProperty, dirA);
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();

                var hosts = FindVisualChildren<MdBlockHost>(previewList).ToList();
                Assert.True(hosts.Count > 0,
                    $"hosts={hosts.Count} items={previewList.Items.Count} vis={previewList.IsVisible} h={previewList.ActualHeight} " +
                    $"c0={previewList.ItemContainerGenerator.ContainerFromIndex(0)?.GetType().Name ?? "null"} " +
                    $"tbCount={FindVisualChildren<TextBlock>(previewList).Count()} base={previewList.GetValue(MarkdownLite.LinkBaseDirProperty)}");
                var hostCtl = hosts[0];
                Assert.Single(FindVisualChildren<TextBlock>(hostCtl).SelectMany(tb => tb.Inlines.OfType<Hyperlink>()));

                // 基目录变化（另存为到别的目录），同一 MdBlock 引用再次 SyncContent：必须重读基目录重建内容
                previewList.SetValue(MarkdownLite.LinkBaseDirProperty, dirB);
                InvokeNonPublic(hostCtl, "SyncContent");
                hostCtl.UpdateLayout(); // Content 替换后 ContentPresenter 要等一次布局才重建可视树
                Assert.Equal("[doc](note.txt)", InlineText(FindVisualChildren<TextBlock>(hostCtl).Single()));
                Assert.Empty(FindVisualChildren<TextBlock>(hostCtl).SelectMany(tb => tb.Inlines.OfType<Hyperlink>()));
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    static void CollectAllTextBlocks(DependencyObject root, List<TextBlock> result)
    {
        if (root is TextBlock tb)
        {
            result.Add(tb);
            return;
        }
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            CollectAllTextBlocks(System.Windows.Media.VisualTreeHelper.GetChild(root, i), result);
    }

    static bool AreInSameTableRow(TextBlock a, TextBlock b)
    {
        if (a.Parent is Border ba && b.Parent is Border bb &&
            ba.Parent is Grid ga && ReferenceEquals(ga, bb.Parent))
            return System.Windows.Controls.Grid.GetRow(ba) == System.Windows.Controls.Grid.GetRow(bb);
        return false;
    }

    // ---------- 修复项 8：批量导出目录枚举跳过 ReparsePoint 且支持枚举期间取消 ----------

    [Fact]
    public async Task BatchExport_Enumeration_SkipsReparsePoints_AndHonorsCancellation()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("jroot");
        Directory.CreateDirectory(Path.Combine(root, "real"));
        File.WriteAllText(Path.Combine(root, "a.md"), "# A", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(root, "real", "b.md"), "# B", MdFileIo.Utf8NoBom);

        // root/loop -> root 的环状 junction：修复前会被入栈无限枚举
        var loop = Path.Combine(root, "loop");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{loop}\" \"{root}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
        })!)
        {
            await p.WaitForExitAsync();
            Assert.True(p.ExitCode == 0 && Directory.Exists(loop),
                "mklink /J failed: " + await p.StandardError.ReadToEndAsync());
        }

        // 枚举器必须跳过 ReparsePoint：结果有界且恰好是两个真实文件（Take 兜底保证旧实现也不会挂死）
        var method = typeof(MdExport).GetMethod("EnumerateMarkdownFiles",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var files = ((IEnumerable<string>)method!.Invoke(null, new object?[] { root, sb.PathInData("out") })!)
            .Take(500)
            .ToList();
        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.EndsWith("a.md", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, f => f.EndsWith("b.md", StringComparison.OrdinalIgnoreCase));

        // 取消令牌在导出开始前即生效：不产出任何文件
        var outDir = sb.PathInData("out");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => MdExport.BatchExportFolderAsync(root, outDir, darkTheme: false, cts.Token));
        Assert.False(Directory.Exists(Path.Combine(outDir, "real")));
    }

    // ---------- 修复项 9：表格单元格支持 \| 转义（归一为字面竖线） ----------

    [Fact]
    public void Parse_Table_SupportsEscapedPipe()
    {
        // 含 \| 的单元格不再被拆列（CommonMark 表格转义语义）
        var doc = MarkdownLite.Parse("| 正则 a\\|b | 说明 |\n| --- | --- |\n| x\\|y | z |");
        var table = Assert.Single(doc.Blocks);
        Assert.Equal(MdBlockKind.Table, table.Kind);
        Assert.Equal(2, table.IntParam);
        Assert.NotNull(table.TableRows);
        Assert.Equal(2, table.TableRows!.Count);
        Assert.True(table.TableRows[0].IsHeader);
        Assert.Equal("正则 a|b", table.TableRows[0].Cells[0]);
        Assert.Equal("说明", table.TableRows[0].Cells[1]);
        Assert.False(table.TableRows[1].IsHeader);
        Assert.Equal("x|y", table.TableRows[1].Cells[0]);
        Assert.Equal("z", table.TableRows[1].Cells[1]);

        // 行末 \|：与外层分隔竖线区分，归一为字面竖线
        var edge = MarkdownLite.Parse("| a \\| | b |\n| --- | --- |\n| c | d |");
        var edgeTable = Assert.Single(edge.Blocks);
        Assert.Equal(2, edgeTable.IntParam);
        Assert.Equal("a |", edgeTable.TableRows![0].Cells[0]);
        Assert.Equal("b", edgeTable.TableRows[0].Cells[1]);

        // 非转义语义的反斜杠保持原样；普通表格结构不受影响
        var plain = MarkdownLite.Parse("| a\\ b | c |\n| --- | --- |\n| d | e |");
        var plainTable = Assert.Single(plain.Blocks);
        Assert.Equal(2, plainTable.IntParam);
        Assert.Equal("a\\ b", plainTable.TableRows![0].Cells[0]);

        // 消费方口径一致：预览纯文本与导出 HTML 都呈现归一后的字面竖线
        Assert.Contains("正则 a|b", MarkdownLite.GetBlockPlainText(table));
        var html = MdExport.ToHtml("| 正则 a\\|b | 说明 |\n| --- | --- |\n| x\\|y | z |", _ => null, "t", darkTheme: false);
        Assert.Contains("<th>正则 a|b</th>", html);
        Assert.Contains("<td>x|y</td>", html);
    }
}
