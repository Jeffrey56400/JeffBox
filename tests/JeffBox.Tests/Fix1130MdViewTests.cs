using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;

namespace JeffBox.Tests;

/// <summary>
/// 发布前（v1.1.0）缺陷修复回归测试：笔记工具视图组
/// （Views/MdToolView、MainWindow.Ipc、MdDraftStore 相关的界面逻辑）。
/// </summary>
public class Fix1130MdViewTests
{
    const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    static object? InvokeNonPublic(object target, string name, params object?[] args)
    {
        var candidates = target.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1
            ? candidates[0]
            : candidates.First(m => m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;

    static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);

    static string CurrentText(MdToolView view) =>
        (string)typeof(MdToolView).GetProperty("CurrentText", PrivateInstance)!.GetValue(view)!;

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

    /// <summary>泵消息直到条件成立或超时（沿用现有测试的 Stopwatch 有界等待，不靠固定 sleep）。</summary>
    static void WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            WpfStaHost.Pump();
    }

    static void ClickDialogButton(Grid dialogRoot, string content)
    {
        var btn = FindVisualChildren<Button>(dialogRoot).First(b => Equals(b.Content, content));
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static string GetDialogMessage(Grid dialogRoot) =>
        string.Join("\n", FindVisualChildren<TextBlock>(dialogRoot).Select(GetText));

    /// <summary>
    /// 把 MdToolView 放进独立窗口；根容器是 Grid，needDialog 时顶替 Application.Current.MainWindow，
    /// 让 ThemeDialog 把弹窗挂进来（用完在 Dispose 里还原 MainWindow）。
    /// </summary>
    sealed class MdViewHost : IDisposable
    {
        public MdToolView View { get; }
        public Window Win { get; }
        public Grid Root { get; } = new();
        Window? _prevMain;

        public MdViewHost(bool needDialog = false, double width = 900, double height = 600)
        {
            Theme.EnsureRegistered();
            View = new MdToolView();
            Root.Children.Add(View);
            Win = new Window
            {
                Width = width,
                Height = height,
                Content = Root,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            Win.Show();
            if (needDialog)
            {
                _prevMain = Application.Current.MainWindow;
                Application.Current.MainWindow = Win;
            }
            WpfStaHost.Pump();
        }

        public TextBox Editor => (TextBox)View.FindName("Editor")!;

        public void Dispose()
        {
            while (ThemeDialog.TryHandleEscape()) { }
            WpfStaHost.Pump();
            if (_prevMain != null || !ReferenceEquals(Application.Current.MainWindow, Win))
                Application.Current.MainWindow = _prevMain;
            Win.Close();
            WpfStaHost.Pump();
        }
    }

    static string DraftFile => Path.Combine(MdDraftStore.DraftDir, "draft.json");

    // ---------- 修复项 1：保存超过只读阈值的文档后 CurrentText 恒为空 ----------

    [Fact]
    public void WriteTo_AboveReadOnlyThreshold_MovesTextIntoReadOnlySource_CurrentTextStaysNonEmpty()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("big.md");
        var saveAsPath = sb.PathInData("big-copy.md");
        // 约 2.2MB（每行约 1.1KB × 2000 行），越过 2MB 只读阈值
        var line = "# h " + new string('x', 1090) + "\n";
        var big = string.Concat(Enumerable.Repeat(line, 2000));
        Assert.True(new UTF8Encoding(false).GetByteCount(big) > 2 * 1024 * 1024);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            var editor = host.Editor;

            SetField(view, "_loading", true);
            editor.Text = big;
            SetField(view, "_loading", false);

            Assert.True((bool)InvokeNonPublic(view, "WriteTo", path)!);
            Assert.True(GetField<bool>(view, "_readOnly"));
            Assert.True(editor.IsReadOnly);
            Assert.Equal("", editor.Text);
            Assert.Equal(big, CurrentText(view));
            Assert.Equal(new FileInfo(path).Length, new UTF8Encoding(false).GetByteCount(big));

            // 再保存 / 另存为 / 导出拿到的都是只读文本源，不能是空串
            Assert.True((bool)InvokeNonPublic(view, "Save")!);
            Assert.Equal(big, CurrentText(view));
            Assert.True((bool)InvokeNonPublic(view, "WriteTo", saveAsPath)!);
            Assert.Equal(new FileInfo(path).Length, new FileInfo(saveAsPath).Length);

            // 与加载时一致：进入预览（分屏关闭），预览有内容
            Assert.True(GetField<bool>(view, "_previewMode"));
            Assert.False(GetField<bool>(view, "_splitActive"));
            Assert.True(GetField<MdDocument>(view, "_doc").Blocks.Count > 0);
        });
    }
}
