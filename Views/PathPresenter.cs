using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace TodoApp.Views;

internal static class PathPresenter
{
    // Keep the source value available for bindings, drag-and-drop and clipboard operations.
    internal static Grid Wrap(TextBox editor)
    {
        var view = new Grid { Margin = editor.Margin };
        view.SetResourceReference(FrameworkElement.MarginProperty, "ToolControlGap");
        editor.Margin = default;
        var label = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(editor.Padding.Left + 1, 0, editor.Padding.Right + 1, 0),
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = editor.FontFamily,
            FontSize = editor.FontSize
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        view.Children.Add(editor);
        view.Children.Add(label);
        var title = AutomationProperties.GetName(editor);
        void Refresh()
        {
            var full = editor.Text;
            editor.ToolTip = string.IsNullOrEmpty(full) ? title : full;
            double width = editor.ActualWidth - label.Margin.Left - label.Margin.Right - 3;
            var displayed = full;
            if (!editor.IsKeyboardFocusWithin && width > 0 && full.Length != 0)
            {
                var face = new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight, editor.FontStretch);
                var dpi = VisualTreeHelper.GetDpi(editor).PixelsPerDip;
                bool Fits(string s) => s.Length <= 2048 && new FormattedText(s, CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, face, editor.FontSize, Brushes.Black, dpi).WidthIncludingTrailingWhitespace <= width;
                displayed = Shorten(full, Fits);
            }
            bool shortForm = displayed != full;
            if (shortForm) editor.Foreground = Brushes.Transparent;
            else editor.ClearValue(Control.ForegroundProperty);
            label.Text = shortForm ? displayed : "";
            label.Visibility = shortForm ? Visibility.Visible : Visibility.Collapsed;
        }
        editor.SizeChanged += (_, _) => Refresh();
        editor.IsKeyboardFocusWithinChanged += (_, _) => Refresh();
        editor.TextChanged += (_, _) => Refresh();
        Refresh();
        return view;
    }

    internal static string Shorten(string text, Func<string, bool> fits)
    {
        if (text.Length == 0 || fits(text)) return text;
        string path = text.TrimEnd('\\', '/');
        if (path.Length == 0) return text;
        int first = path.AsSpan().IndexOfAny('\\', '/');
        string root = first is >= 0 and <= 3 ? path[..(first + 1)] : "";
        string marker = root + "…";
        if (!fits(marker)) marker = "…";
        // Show complete trailing components whenever possible.
        string? best = null;
        for (int pos = path.AsSpan().LastIndexOfAny('\\', '/'); pos >= root.Length; pos = path.AsSpan(0, pos).LastIndexOfAny('\\', '/'))
        {
            if (path.Length - pos > 2048) break;
            var candidate = marker + path[pos..];
            if (!fits(candidate)) break;
            best = candidate;
        }
        if (best != null) return best;
        var tail = path[Math.Max(0, path.Length - 2048)..];
        if (char.IsLowSurrogate(tail[0])) tail = tail[1..];
        var starts = StringInfo.ParseCombiningCharacters(tail);
        int lo = 0, hi = starts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (fits(marker + tail[starts[mid]..])) hi = mid;
            else lo = mid + 1;
        }
        return lo == starts.Length ? marker : marker + tail[starts[lo]..];
    }
}
