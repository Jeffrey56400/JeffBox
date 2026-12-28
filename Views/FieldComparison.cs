using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed class FieldComparison : StackPanel
{
    readonly TextBlock _caption = Label("", 12, true, "TextSub", new Thickness(0, 3, 0, 4));
    readonly StackPanel _fields = new();
    readonly ScrollViewer _viewport;
    readonly TextBox _plain;
    readonly Expander _all;

    internal FieldComparison()
    {
        _viewport = new ScrollViewer
        {
            Content = _fields,
            MaxHeight = 128,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _plain = Input(L("详细变化", "Details"), lines: 4, readOnly: true);
        _all = new Expander
        {
            Header = L("完整记录 · 可选取复制", "Full record · select to copy"),
            Content = _plain,
            Margin = new Thickness(0, 5, 0, 8)
        };
        _all.SetResourceReference(Control.ForegroundProperty, "TextSub");
        Children.Add(_caption);
        Children.Add(_viewport);
        Children.Add(_all);
        Visibility = Visibility.Collapsed;
    }

    internal void Display(TableChange? row, string? field)
    {
        _fields.Children.Clear();
        _plain.Clear();
        _viewport.ScrollToTop();
        Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        if (row == null) return;
        _plain.Text = row.Inspect();
        string left = row.LeftRow == 0 ? "–" : row.LeftRow.ToString();
        string right = row.RightRow == 0 ? "–" : row.RightRow.ToString();
        _caption.Text = row.Key + "   ·   " + row.Tag + "   ·   " + L("原表行 ", "Before row ") + left +
            L("   /   新表行 ", "   /   After row ") + right;
        _caption.TextWrapping = TextWrapping.NoWrap;
        _caption.TextTrimming = TextTrimming.CharacterEllipsis;
        _caption.ToolTip = row.Key;
        if (row.Cells.Length == 0)
        {
            var line = Label(_plain.Text, 13, false, "TextBody", Gap);
            _fields.Children.Add(line);
        }
        else
        {
            foreach (var cell in row.Cells.Where(c => field == null || c.Field == field))
                _fields.Children.Add(Pair(cell));
        }
        if (Motion.Enabled && IsVisible)
            _viewport.BeginAnimation(OpacityProperty, Motion.Transition(.65, 1, 130));
    }

    static Grid Pair(CellDelta cell)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 8, 2) };
        foreach (var weight in new[] { 1.1, 2, .34, 2, 1 })
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(weight, GridUnitType.Star) });
        void AddCell(TextBlock text, int col)
        {
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(4, 3, 4, 3);
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.MaxHeight = 66;
            Grid.SetColumn(text, col);
            grid.Children.Add(text);
        }
        AutomationProperties.SetName(grid, cell.Detail);
        AddCell(Label(cell.Field, 13, true, "TextBody"), 0);
        AddCell(Value(cell.Before, cell.After, false), 1);
        AddCell(Label("→", 13, true, "TextSub"), 2);
        AddCell(Value(cell.After, cell.Before, true), 3);
        if (cell.Delta is decimal d)
        {
            var delta = Label("Δ " + (d > 0 ? "+" : "") + d, 13, true, "Accent");
            delta.HorizontalAlignment = HorizontalAlignment.Right;
            AddCell(delta, 4);
        }
        grid.ToolTip = cell.Detail;
        return grid;
    }

    static TextBlock Value(string? raw, string? other, bool after)
    {
        if (string.IsNullOrEmpty(raw))
            return Label(raw == null ? L("缺列", "Missing column") : L("空值", "Empty"), 12, true, "TextSub");
        var label = Label("", 13);
        var (start, end) = Difference(raw, other ?? "");
        label.Inlines.Add(new Run(raw[..start]));
        var highlight = new Run(raw[start..end]) { FontWeight = FontWeights.SemiBold };
        highlight.SetResourceReference(TextElement.BackgroundProperty, "SubtleFill");
        highlight.SetResourceReference(TextElement.ForegroundProperty, after ? "Success" : "Danger");
        label.Inlines.Add(highlight);
        label.Inlines.Add(new Run(raw[end..]));
        return label;
    }

    // Keep combining marks and surrogate pairs intact. Avoid scanning very long cells on selection.
    internal static (int Start, int End) Difference(string text, string other)
    {
        if (text.Length > 1024 || other.Length > 1024 || text.Length == 0) return (0, text.Length);
        var a = StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToArray();
        var b = StringInfo.ParseCombiningCharacters(other).Append(other.Length).ToArray();
        bool Same(int i, int j) => text.AsSpan(a[i], a[i + 1] - a[i]).SequenceEqual(other.AsSpan(b[j], b[j + 1] - b[j]));
        int lo = 0, end = a.Length - 1, right = b.Length - 1;
        while (lo < end && lo < right && Same(lo, lo)) lo++;
        while (end > lo && right > lo && Same(end - 1, right - 1)) { end--; right--; }
        return (a[lo], a[end]);
    }
}
