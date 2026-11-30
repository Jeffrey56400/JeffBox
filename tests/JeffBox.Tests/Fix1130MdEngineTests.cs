using System.IO;
using System.Reflection;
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
}
