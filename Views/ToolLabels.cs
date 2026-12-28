using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;

// Only labels created by the UI participate. Never replace user-entered text.
internal static class ToolLabels
{
    sealed record Pair(string Chinese, string English);
    static readonly ConditionalWeakTable<string, Pair> Labels = new();
    static readonly string[] Keys = ["Save", "Cancel", "Actions.Undo", "Quick.Inbox", "Kit.Title", "Kit.Local", "Kit.Confirm", "Done", "NavMd", "Look.Title", ..ToolCatalog.More.Select(t => t.Key)];
    internal static string Text(string zh, string en, string expression)
    {
        if (!expression.StartsWith('"') && !expression.StartsWith("$\"",StringComparison.Ordinal)) return Loc.Lang == "en" ? en : zh;
        if (zh.Length == 0 || en.Length == 0) return Loc.Lang == "en" ? en : zh;
        // Literal strings can be interned and shared by controls with different meanings.
        if (Labels.TryGetValue(zh,out var first) && first.English != en) zh = new string(zh.AsSpan());
        if (Labels.TryGetValue(en,out var second) && second.Chinese != zh) en = new string(en.AsSpan());
        var pair = Labels.GetValue(zh, _ => new Pair(zh, en));
        Labels.GetValue(en, _ => pair);
        return Loc.Lang == "en" ? en : zh;
    }

    internal static string Translate(string value)
    {
        if (Labels.TryGetValue(value, out var pair)) return Loc.Lang == "en" ? pair.English : pair.Chinese;
        foreach (var k in Keys)
            if (Loc.IsLabel(k, value)) return Loc.Get(k);
        return value;
    }

    internal static IEnumerable<FrameworkElement> Controls(DependencyObject parent)
    {
        if (parent is FrameworkElement root) yield return root;
        if (parent is TextBox or TextBlock or ItemsControl or PasswordBox) yield break;
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().ToList())
            foreach (var el in Controls(child)) yield return el;
    }
    internal static void Refresh(DependencyObject root)
    {
        foreach (var c in Controls(root))
        {
            if (c is TextBlock label && !BindingOperations.IsDataBound(label, TextBlock.TextProperty) && label.Text.Length > 0)
            {
                var next = Translate(label.Text);
                if (next != label.Text) label.Text = next;
            }
            if (c is ButtonBase b && b.Content is string s && !BindingOperations.IsDataBound(b, ContentControl.ContentProperty))
                b.Content = Translate(s);
            if (c is Expander expander && expander.Header is string header && !BindingOperations.IsDataBound(expander, HeaderedContentControl.HeaderProperty))
                expander.Header = Translate(header);
            if (c.ToolTip is string hint && !BindingOperations.IsDataBound(c, FrameworkElement.ToolTipProperty)) c.ToolTip = Translate(hint);
            if (c is DateField date) date.RefreshLocale();
            string name = AutomationProperties.GetName(c);
            if (!string.IsNullOrEmpty(name) && !BindingOperations.IsDataBound(c, AutomationProperties.NameProperty))
                AutomationProperties.SetName(c, Translate(name));
        }
    }

}

public sealed class ToolOptionText : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        values.Length == 0 || values[0] == DependencyProperty.UnsetValue ? "" :
        values[0] is string label ? ToolLabels.Translate(label) : values[0]?.ToString() ?? "";
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

internal sealed partial class ToolPage
{
    Action? _languageChanged;
    internal void RefreshLabels()
    {
        ToolLabels.Refresh(this);
        if (Results != null) ToolLabels.Refresh(Results);
        _languageChanged?.Invoke();
    }

    // A default stops being a label permanently after the first edit, even if the user retypes it.
    internal void LocalizeDefault(TextBox field, Func<bool> canReplace, Action<string>? replace = null)
    {
        bool edited = false, updating = false;
        field.TextChanged += (_, _) => { if (!updating) edited = true; };
        _languageChanged += () =>
        {
            if (edited || !canReplace()) return;
            var text = ToolLabels.Translate(field.Text);
            if (text == field.Text) return;
            updating = true;
            try { if (replace != null) replace(text); else field.Text = text; }
            finally { updating = false; }
        };
    }
}

public partial class ToolboxWindow
{
    void QueueActions()
    {
        if (_actionQueued || ClosedForWork) return;
        _actionQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _actionQueued = false;
            if (ClosedForWork || _active == null || _active.Running || FinderMask.IsVisible || Viewport.ViewportHeight <= 0) return;
            var page = _active;
            var primaries = ToolLabels.Controls(_active).OfType<Button>()
                .Where(b => b.IsVisible && b.IsEnabled && !Equals(b.Tag, "CalendarDay") && b.Style == FindResource("AddBtn"))
                .Where(b =>
                {
                    var pos = b.TranslatePoint(new Point(), Viewport);
                    return pos.Y < -1 || pos.Y + b.ActualHeight > Viewport.ViewportHeight + 1;
                }).TakeLast(2).ToArray();
            Sticky.MaxWidth = Math.Max(160, Viewport.ActualWidth * .63);
            if (Sticky.Children.Count == primaries.Length && Sticky.Children.OfType<Button>().Select(x => x.Tag).SequenceEqual(primaries)) return;
            Sticky.Children.Clear();
            foreach (var target in primaries)
            {
                var btn = new Button { Style = ToolUi.StyleOf("ChipBtn"), Margin = new(4, 0, 0, 0), Padding = new(10, 4, 10, 4), Tag = target };
                btn.SetBinding(ContentControl.ContentProperty, new Binding("Content") { Source = target });
                btn.SetBinding(IsEnabledProperty, new Binding("IsEnabled") { Source = target });
                btn.Click += (_, _) => { if (_active == page && target.IsVisible && target.IsEnabled && !page.Running) target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
                Sticky.Children.Add(btn);
            }
        }));
    }
}
