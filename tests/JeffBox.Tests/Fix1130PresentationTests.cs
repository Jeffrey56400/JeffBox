using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Microsoft.Win32;
using TodoApp.Services;
using Application = System.Windows.Application;

namespace JeffBox.Tests;

/// <summary>
/// 发布前（v1.1.0）修复回归测试：界面结构与发布工程组。
/// 覆盖：SlimProgress 进度条填充、系统集成失败文案、.md 关联注册表默认值、
/// README 快捷键表与实现一致、检查更新失败原因展示。
/// publish.ps1 的产物清理为脚本行为，无法在 xunit 中安全执行完整发布，仅做静态核对（见提交说明）。
/// </summary>
public class Fix1130PresentationTests
{
    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TodoApp.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    // ---------- 修复项 1：SlimProgress 缺 PART_TRACK，DoneBar 永远不显示填充 ----------

    /// <summary>从仓库的 MainWindow.xaml 原文提取 SlimProgress 样式，保证测的是真实模板。</summary>
    static Style LoadSlimProgressStyleFromMainWindowXaml()
    {
        var xaml = File.ReadAllText(Path.Combine(FindRepoRoot(), "MainWindow.xaml"));
        var start = xaml.IndexOf("<Style x:Key=\"SlimProgress\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "MainWindow.xaml 中找不到 SlimProgress 样式");
        const string endTag = "</Style>";
        var end = xaml.IndexOf(endTag, start);
        Assert.True(end > start, "SlimProgress 样式未闭合");
        var snippet = xaml.Substring(start, end + endTag.Length - start);
        var wrapped =
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n" +
            "                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n" +
            snippet + "\n</ResourceDictionary>";
        var rd = Assert.IsType<ResourceDictionary>(XamlReader.Parse(wrapped));
        Assert.True(rd.Contains("SlimProgress"), "SlimProgress 样式解析后缺失");
        return Assert.IsType<Style>(rd["SlimProgress"]);
    }

    [Fact]
    public void SlimProgress_IndicatorWidthFollowsValue_RequiresPartTrack()
    {
        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            var win = new Window
            {
                Width = 320,
                Height = 120,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            var host = new Grid();
            win.Content = host;
            try
            {
                Theme.Apply(Theme.Light);
                var pb = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = 0,
                    Width = 220,
                    Height = 5,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Style = LoadSlimProgressStyleFromMainWindowXaml(),
                };
                host.Children.Add(pb);
                win.Show();
                WpfStaHost.Pump();

                // 模拟 UpdateStats：完成 60% 后底部进度条应出现对应宽度的填充
                pb.Value = 60;
                WpfStaHost.Pump();

                var indicator = Assert.IsType<Border>(pb.Template.FindName("PART_Indicator", pb));
                Assert.True(pb.Template.FindName("PART_Track", pb) is FrameworkElement,
                    "SlimProgress 模板必须提供 PART_Track，否则 WPF 不会计算 PART_Indicator 宽度");
                Assert.True(indicator.ActualWidth > 0,
                    $"完成 60% 时指示条宽度应为正数，实际 {indicator.ActualWidth}（PART_Track 缺失时永远为 0，DoneBar 不显示填充）");
            }
            finally
            {
                Theme.Apply(prevTheme);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    // ---------- 修复项 2：系统集成三类失败提示错用「导入失败」文案 ----------

    [Fact]
    public void SystemIntegrationFailureMessages_ResolveToFittingLocalizedText()
    {
        var prev = Loc.Lang;
        try
        {
            var keys = new[] { "Shell.AutoStartFail", "Shell.MdAssocFail", "Shell.RemoveIntegrationFail" };

            Loc.Init("zh");
            foreach (var key in keys)
            {
                var zh = Loc.Get(key);
                Assert.False(string.IsNullOrWhiteSpace(zh));
                Assert.NotEqual(key, zh); // 键缺失时 Get 返回键名本身直接进 UI
            }

            Loc.Init("en");
            foreach (var key in keys)
            {
                var en = Loc.Get(key);
                Assert.False(string.IsNullOrWhiteSpace(en));
                Assert.NotEqual(key, en);
            }

            // 三类失败文案互不相同，用户能区分到底是哪一步失败
            Loc.Init("zh");
            Assert.NotEqual(Loc.Get("Shell.AutoStartFail"), Loc.Get("Shell.MdAssocFail"));
            Assert.NotEqual(Loc.Get("Shell.AutoStartFail"), Loc.Get("Shell.RemoveIntegrationFail"));
            Assert.NotEqual(Loc.Get("Shell.MdAssocFail"), Loc.Get("Shell.RemoveIntegrationFail"));
        }
        finally
        {
            Loc.Init(prev);
        }
    }

    [Fact]
    public void MainWindowSettings_DoesNotReuseImportFailedForIntegrationFailures()
    {
        // 回归守卫：开机自启 / MD 关联 / 移除集成的失败提示不得再错用「导入失败」词条
        var src = File.ReadAllText(Path.Combine(FindRepoRoot(), "MainWindow.Settings.cs"));
        Assert.DoesNotContain("ImportFailed", src);
    }

    // ---------- 修复项 3：关闭 .md 关联把 HKCU 默认值写成空串而非删除，遮蔽 HKLM 关联 ----------

    /// <summary>在 HKCU 下创建一次性测试根键（独立 guid 命名），绝不触碰真实 .md 关联与自启动项。</summary>
    static string CreateRegistryTestRoot()
    {
        var path = @"Software\JeffBoxTest_" + Guid.NewGuid().ToString("N");
        Registry.CurrentUser.CreateSubKey(path).Dispose();
        return path;
    }

    static void TryDeleteTestKey(string baseName)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(baseName, throwOnMissingSubKey: false); }
        catch { /* 清理失败不影响测试结果 */ }
    }

    static string? ReadDefault(string baseName, string extName) =>
        Registry.CurrentUser.OpenSubKey(baseName + @"\Software\Classes\" + extName)?.GetValue("") as string;

    [Fact]
    public void EnableThenDisableMdAssociation_DefaultDeletedNotEmptied()
    {
        var baseName = CreateRegistryTestRoot();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(baseName, writable: true);
            Assert.NotNull(root);

            // 用户开启 .md 关联：扩展名默认值应指向本程序 ProgId
            SystemIntegration.ApplyMdAssociation(true, exePath: @"C:\JeffBox\JeffBox.exe", isSandbox: false, root: root!);
            Assert.Equal(SystemIntegration.MdProgId, ReadDefault(baseName, ".md"));
            Assert.Equal(SystemIntegration.MdProgId, ReadDefault(baseName, ".markdown"));

            // 用户再关闭：默认值应被删除（合并视图回退 HKLM），修复前写成空串残留遮蔽
            SystemIntegration.ApplyMdAssociation(false, exePath: @"C:\JeffBox\JeffBox.exe", isSandbox: false, root: root!);
            Assert.Null(ReadDefault(baseName, ".md"));
            Assert.Null(ReadDefault(baseName, ".markdown"));
        }
        finally
        {
            TryDeleteTestKey(baseName);
        }
    }

    [Fact]
    public void DisableMdAssociation_KeepsForeignProgIdDefault()
    {
        var baseName = CreateRegistryTestRoot();
        try
        {
            using (var ext = Registry.CurrentUser.CreateSubKey(baseName + @"\Software\Classes\.md"))
                ext.SetValue("", "OtherApp.Markdown");
            using var root = Registry.CurrentUser.OpenSubKey(baseName, writable: true);

            // 默认值属于别的程序时不得误删（避免破坏其他软件的关联）
            SystemIntegration.ApplyMdAssociation(false, exePath: @"C:\JeffBox\JeffBox.exe", isSandbox: false, root: root!);
            Assert.Equal("OtherApp.Markdown", ReadDefault(baseName, ".md"));
        }
        finally
        {
            TryDeleteTestKey(baseName);
        }
    }

    [Fact]
    public void DisableMdAssociation_InSandbox_DoesNotTouchRegistry()
    {
        var baseName = CreateRegistryTestRoot();
        try
        {
            using (var ext = Registry.CurrentUser.CreateSubKey(baseName + @"\Software\Classes\.md"))
                ext.SetValue("", SystemIntegration.MdProgId);
            using var root = Registry.CurrentUser.OpenSubKey(baseName, writable: true);

            // 沙箱环境下不写注册表的行为保持不变
            SystemIntegration.ApplyMdAssociation(false, exePath: @"C:\JeffBox\JeffBox.exe", isSandbox: true, root: root!);
            Assert.Equal(SystemIntegration.MdProgId, ReadDefault(baseName, ".md"));
        }
        finally
        {
            TryDeleteTestKey(baseName);
        }
    }

    [Fact]
    public void RemoveAllIntegration_ClearsEmptyLeftoverDefault_ButKeepsForeign()
    {
        var baseName = CreateRegistryTestRoot();
        try
        {
            // 旧版本「关闭关联」遗留的空串默认值：移除集成时也应清掉，否则遮蔽仍在
            using (var md = Registry.CurrentUser.CreateSubKey(baseName + @"\Software\Classes\.md"))
            {
                md.SetValue("", string.Empty);
                using var progIds = md.CreateSubKey("OpenWithProgids");
                progIds.SetValue(SystemIntegration.MdProgId, string.Empty);
            }
            // 另一扩展名挂的是别的程序的 ProgId：不得误删
            using (var mdd = Registry.CurrentUser.CreateSubKey(baseName + @"\Software\Classes\.markdown"))
                mdd.SetValue("", "OtherApp.Markdown");
            using var root = Registry.CurrentUser.OpenSubKey(baseName, writable: true);

            SystemIntegration.RemoveAllIntegration(isSandbox: false, root: root!);

            Assert.Null(ReadDefault(baseName, ".md"));
            Assert.Equal("OtherApp.Markdown", ReadDefault(baseName, ".markdown"));
        }
        finally
        {
            TryDeleteTestKey(baseName);
        }
    }

    // ---------- 修复项 5：README 快捷键表把跨文档搜索写成 Shift+F，实际实现是 Ctrl+Shift+F ----------

    [Fact]
    public void ReadmeShortcutTables_MatchImplementedCrossDocSearchHotkey()
    {
        // 实现（MdToolView.View_PreviewKeyDown）要求 Ctrl+Shift+F 才打开跨文档搜索面板
        foreach (var file in new[] { "README.md", "README.zh-CN.md" })
        {
            var lines = File.ReadAllLines(Path.Combine(FindRepoRoot(), file));
            var rows = lines
                .Where(l => (l.Contains("cross-doc search") || l.Contains("跨文档搜索")) && l.Contains("Ctrl+N"))
                .ToList();
            Assert.True(rows.Count == 1, $"{file} 中应恰有一条笔记快捷键表行，实际 {rows.Count}");

            var row = rows[0];
            Assert.Contains("Ctrl+Shift+F", row);
            // 去掉正确的 Ctrl+Shift+F 后不得再残留裸 Shift+F
            var residual = row.Replace("Ctrl+Shift+F", "");
            Assert.DoesNotContain("Shift+F", residual);
        }
    }

    // ---------- 修复项 6：检查更新失败的具体原因在 UI 被折叠成「无法连接 GitHub Releases」 ----------

    [Fact]
    public void UpdateFailureDescription_ShowsSpecificReason()
    {
        var prev = Loc.Lang;
        try
        {
            // 修复前不存在该辅助方法（Failed 一律弹固定文案）
            var method = typeof(TodoApp.MainWindow).GetMethod("DescribeUpdateFailure",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(method);

            Loc.Init("zh");
            var generic = Loc.Get("Shell.UpdateFailed");

            // HTTP 状态码（如 GitHub API 未认证限流的 403）必须透传，而不是「无法连接」
            var http = Assert.IsType<string>(method!.Invoke(null, ["HTTP 403"]));
            Assert.Contains("403", http);
            Assert.NotEqual(generic, http);

            // 元数据无效要单列，不与网络问题混为一谈
            var badMeta = Assert.IsType<string>(method.Invoke(null, ["Invalid release metadata"]));
            Assert.False(string.IsNullOrWhiteSpace(badMeta));
            Assert.NotEqual(generic, badMeta);
            Assert.NotEqual(http, badMeta);

            // 网络异常消息原文必须透传给用户（末尾句号由格式串自带的「。」承担，不再重复嵌入）
            var netErr = Assert.IsType<string>(method.Invoke(null, ["No such host is known."]));
            Assert.Contains("No such host is known", netErr);
            Assert.DoesNotContain("known.。", netErr);
            Assert.NotEqual(generic, netErr);

            // 无具体原因时退回通用文案
            Assert.Equal(generic, Assert.IsType<string>(method.Invoke(null, [null])));
            Assert.Equal(generic, Assert.IsType<string>(method.Invoke(null, ["  "])));

            // 英文下同样成立且含义对应
            Loc.Init("en");
            var httpEn = Assert.IsType<string>(method.Invoke(null, ["HTTP 403"]));
            Assert.Contains("403", httpEn);
            Assert.NotEqual(Loc.Get("Shell.UpdateFailed"), httpEn);
        }
        finally
        {
            Loc.Init(prev);
        }
    }

    [Fact]
    public void UpdateFailureDescription_MessageEndingWithPeriod_HasNoDoublePunctuation()
    {
        var prev = Loc.Lang;
        try
        {
            var method = typeof(TodoApp.MainWindow).GetMethod("DescribeUpdateFailure",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;

            // .NET 异常消息几乎都以句号结尾：代入带句号的格式串后不得出现「.。」/「..」/「。。」
            var endings = new[] { "A task was canceled.", "No such host is known.", "连接超时。", "Request timed out.. " };
            foreach (var lang in new[] { "zh", "en" })
            {
                Loc.Init(lang);
                var prefix = Loc.Get("Shell.UpdateFailedDetailFmt").Split("{0}")[0];
                foreach (var msg in endings)
                {
                    var text = Assert.IsType<string>(method.Invoke(null, [msg]));
                    Assert.StartsWith(prefix, text); // 仍是「检查更新失败：…」/「Update check failed: …」
                    Assert.DoesNotContain(".。", text);
                    Assert.DoesNotContain("。。", text);
                    Assert.DoesNotContain("..", text);
                    Assert.DoesNotContain("。.", text);
                    Assert.Contains(msg.Trim().TrimEnd('.', '。'), text); // 异常原文（去掉末尾句号）仍然透传
                }
            }

            // 只剩标点的异常消息没有信息量：退回通用文案
            Loc.Init("zh");
            Assert.Equal(Loc.Get("Shell.UpdateFailed"), Assert.IsType<string>(method.Invoke(null, [". 。"])));
        }
        finally
        {
            Loc.Init(prev);
        }
    }
}
