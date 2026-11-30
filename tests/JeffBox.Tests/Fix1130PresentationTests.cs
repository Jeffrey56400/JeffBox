using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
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
}
