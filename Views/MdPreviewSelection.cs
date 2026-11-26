using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace TodoApp.Views;

/// <summary>
/// Markdown 预览区文字划词选择与搜索高亮：
/// 在保持轻量 TextBlock + 分块加载的同时支持跨块拖拽选区、Ctrl+C 复制、Ctrl+A 全选、右键复制，
/// 以及 Ctrl+F 搜索命中的精确字符范围高亮。
/// </summary>
public sealed class MdPreviewSelection
{
    readonly StackPanel _panel;
    readonly PreviewAdorner _adorner;
    readonly List<TextBlock> _textBlocks = new();
    bool _adorned;

    bool _mouseDown;
    bool _dragging;
    Point _downPoint;

    int _anchorIdx = -1;
    TextPointer? _anchorPtr;
    int _activeIdx = -1;
    TextPointer? _activePtr;

    TextBlock? _findTb;
    int _findStart;
    int _findLength;

    public bool HasSelection => _anchorIdx >= 0 && _activeIdx >= 0 && _anchorPtr != null && _activePtr != null &&
                                (_anchorIdx != _activeIdx || _anchorPtr.CompareTo(_activePtr) != 0);

    public MdPreviewSelection(StackPanel panel)
    {
        _panel = panel;
        _adorner = new PreviewAdorner(this, _panel);
        _panel.Background ??= Brushes.Transparent;
        _panel.PreviewMouseLeftButtonDown += OnMouseDown;
        _panel.PreviewMouseMove += OnMouseMove;
        _panel.PreviewMouseLeftButtonUp += OnMouseUp;
        _panel.LayoutUpdated += (_, _) =>
        {
            if (HasSelection || _findTb != null) _adorner.InvalidateVisual();
        };
    }

    public void RefreshVisualTree()
    {
        _textBlocks.Clear();
        CollectTextBlocks(_panel, _textBlocks);
        foreach (var tb in _textBlocks)
        {
            if (tb.Cursor == null || tb.Cursor == Cursors.Arrow)
                tb.Cursor = Cursors.IBeam;
        }
        EnsureAdornerAttached();
    }

    public void ClearSelection()
    {
        if (_anchorIdx < 0 && _activeIdx < 0) return;
        _anchorIdx = -1;
        _activeIdx = -1;
        _anchorPtr = null;
        _activePtr = null;
        _adorner.InvalidateVisual();
    }

    public void ClearFindHighlight()
    {
        if (_findTb == null) return;
        _findTb = null;
        _findStart = 0;
        _findLength = 0;
        _adorner.InvalidateVisual();
    }

    public Rect? HighlightBlockRange(FrameworkElement blockElement, int charOffset, int length)
    {
        RefreshVisualTree();
        var targets = new List<TextBlock>();
        CollectTextBlocks(blockElement, targets);
        int remaining = charOffset;
        foreach (var tb in targets)
        {
            var plainLen = GetPlainTextLength(tb);
            if (remaining < plainLen)
            {
                _findTb = tb;
                _findStart = remaining;
                _findLength = Math.Min(length, plainLen - remaining);
                EnsureAdornerAttached();
                _adorner.InvalidateVisual();

                var (p0, p1) = GetPointersByOffset(tb, _findStart, _findLength);
                if (p0 != null && p1 != null)
                {
                    try
                    {
                        var r0 = p0.GetCharacterRect(LogicalDirection.Forward);
                        var r1 = p1.GetCharacterRect(LogicalDirection.Backward);
                        if (!r0.IsEmpty && !r1.IsEmpty)
                        {
                            var rect = Rect.Union(r0, r1);
                            return tb.TransformToAncestor(_panel).TransformBounds(rect);
                        }
                    }
                    catch { }
                }
                return null;
            }
            remaining -= plainLen + 1; // +1 对应 GetBlockPlainText 的 \t / \n 分隔
        }
        return null;
    }

    public void SelectAll()
    {
        RefreshVisualTree();
        if (_textBlocks.Count == 0) return;
        _anchorIdx = 0;
        _anchorPtr = _textBlocks[0].ContentStart;
        _activeIdx = _textBlocks.Count - 1;
        _activePtr = _textBlocks[^1].ContentEnd;
        EnsureAdornerAttached();
        _adorner.InvalidateVisual();
    }

    public bool CopySelection()
    {
        if (!HasSelection) return false;
        var text = GetSelectedText();
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public string GetSelectedText()
    {
        if (!HasSelection) return "";
        RefreshVisualTree();
        if (_textBlocks.Count == 0) return "";
        if (!TryGetNormalizedRange(out var startIdx, out var startPtr, out var endIdx, out var endPtr))
            return "";

        var sb = new StringBuilder();
        for (int i = startIdx; i <= endIdx && i < _textBlocks.Count; i++)
        {
            var tb = _textBlocks[i];
            var p0 = i == startIdx ? startPtr : tb.ContentStart;
            var p1 = i == endIdx ? endPtr : tb.ContentEnd;
            var part = new TextRange(p0, p1).Text;
            if (sb.Length > 0)
            {
                sb.Append(AreInSameTableRow(_textBlocks[i - 1], tb) ? '\t' : '\n');
            }
            sb.Append(part);
        }
        return sb.ToString();
    }

    void EnsureAdornerAttached()
    {
        if (_adorned) return;
        var layer = AdornerLayer.GetAdornerLayer(_panel);
        if (layer == null) return;
        layer.Add(_adorner);
        _adorned = true;
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        RefreshVisualTree();
        _mouseDown = true;
        _dragging = false;
        _downPoint = e.GetPosition(_panel);

        // 若未按 Shift 点击且非超链接导航准备，先记录起点；真正拖拽超过阈值才捕获鼠标
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && _anchorIdx >= 0)
        {
            if (HitText(_downPoint, out var idx, out var ptr))
            {
                _activeIdx = idx;
                _activePtr = ptr;
                EnsureAdornerAttached();
                _adorner.InvalidateVisual();
                e.Handled = true;
            }
        }
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_mouseDown || e.LeftButton != MouseButtonState.Pressed) return;
        var pt = e.GetPosition(_panel);
        if (!_dragging)
        {
            if (Math.Abs(pt.X - _downPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pt.Y - _downPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            if (!HitText(_downPoint, out var aIdx, out var aPtr))
            {
                _mouseDown = false;
                return;
            }
            _anchorIdx = aIdx;
            _anchorPtr = aPtr;
            _activeIdx = aIdx;
            _activePtr = aPtr;
            _dragging = true;
            _panel.CaptureMouse();
        }

        if (HitText(pt, out var idx, out var ptr))
        {
            _activeIdx = idx;
            _activePtr = ptr;
            EnsureAdornerAttached();
            _adorner.InvalidateVisual();
        }
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mouseDown) return;
        _mouseDown = false;
        if (_dragging)
        {
            _dragging = false;
            if (_panel.IsMouseCaptured) _panel.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        // 普通单击（非拖拽且非 Hyperlink）：清除已有选区
        if (e.OriginalSource is FrameworkContentElement) return; // Hyperlink/Run 自行处理点击
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            ClearSelection();
    }

    bool HitText(Point panelPt, out int tbIndex, out TextPointer pointer)
    {
        tbIndex = -1;
        pointer = null!;
        if (_textBlocks.Count == 0) return false;

        int bestIdx = -1;
        double bestDist = double.MaxValue;

        for (int i = 0; i < _textBlocks.Count; i++)
        {
            var tb = _textBlocks[i];
            if (!tb.IsVisible || tb.ActualWidth <= 0 || tb.ActualHeight <= 0) continue;
            Rect bounds;
            try
            {
                bounds = tb.TransformToAncestor(_panel).TransformBounds(new Rect(0, 0, tb.ActualWidth, tb.ActualHeight));
            }
            catch { continue; }

            if (bounds.Contains(panelPt))
            {
                bestIdx = i;
                break;
            }

            double dy = panelPt.Y < bounds.Top ? bounds.Top - panelPt.Y
                : panelPt.Y > bounds.Bottom ? panelPt.Y - bounds.Bottom : 0;
            double dx = panelPt.X < bounds.Left ? bounds.Left - panelPt.X
                : panelPt.X > bounds.Right ? panelPt.X - bounds.Right : 0;
            double dist = dy * 1000 + dx;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }

        if (bestIdx < 0) return false;
        var target = _textBlocks[bestIdx];
        Point local;
        try
        {
            local = _panel.TransformToDescendant(target).Transform(panelPt);
        }
        catch
        {
            return false;
        }
        local.X = Math.Clamp(local.X, 0, Math.Max(0, target.ActualWidth - 0.5));
        local.Y = Math.Clamp(local.Y, 0, Math.Max(0, target.ActualHeight - 0.5));
        var ptr = target.GetPositionFromPoint(local, snapToText: true);
        if (ptr == null) return false;

        tbIndex = bestIdx;
        pointer = ptr;
        return true;
    }

    bool TryGetNormalizedRange(out int startIdx, out TextPointer startPtr, out int endIdx, out TextPointer endPtr)
    {
        startIdx = _anchorIdx;
        startPtr = _anchorPtr!;
        endIdx = _activeIdx;
        endPtr = _activePtr!;
        if (startIdx < 0 || endIdx < 0 || startPtr == null || endPtr == null) return false;

        if (startIdx > endIdx || (startIdx == endIdx && startPtr.CompareTo(endPtr) > 0))
        {
            (startIdx, endIdx) = (endIdx, startIdx);
            (startPtr, endPtr) = (endPtr, startPtr);
        }
        return true;
    }

    static bool AreInSameTableRow(TextBlock a, TextBlock b)
    {
        if (a.Parent is Border ba && b.Parent is Border bb &&
            ba.Parent is Grid ga && ReferenceEquals(ga, bb.Parent))
            return Grid.GetRow(ba) == Grid.GetRow(bb);
        return false;
    }

    static void CollectTextBlocks(DependencyObject root, List<TextBlock> result)
    {
        if (root is TextBlock tb)
        {
            result.Add(tb);
            return;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
            CollectTextBlocks(VisualTreeHelper.GetChild(root, i), result);
    }

    static int GetPlainTextLength(TextBlock tb) =>
        new TextRange(tb.ContentStart, tb.ContentEnd).Text.Length;

    static (TextPointer? Start, TextPointer? End) GetPointersByOffset(TextBlock tb, int startOffset, int length)
    {
        var start = AdvanceChars(tb.ContentStart, startOffset);
        if (start == null) return (null, null);
        var end = AdvanceChars(start, length) ?? tb.ContentEnd;
        return (start, end);
    }

    static TextPointer? AdvanceChars(TextPointer from, int count)
    {
        var cur = from;
        int left = count;
        while (cur != null && left > 0)
        {
            if (cur.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                int runLen = cur.GetTextRunLength(LogicalDirection.Forward);
                if (runLen >= left)
                    return cur.GetPositionAtOffset(left, LogicalDirection.Forward);
                left -= runLen;
                cur = cur.GetPositionAtOffset(runLen, LogicalDirection.Forward);
            }
            else
            {
                cur = cur.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
        return cur;
    }

    sealed class PreviewAdorner : Adorner
    {
        readonly MdPreviewSelection _owner;

        public PreviewAdorner(MdPreviewSelection owner, UIElement adornedElement) : base(adornedElement)
        {
            _owner = owner;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var selBrush = CreateSelectionBrush();
            if (_owner.HasSelection && _owner.TryGetNormalizedRange(out var sIdx, out var sPtr, out var eIdx, out var ePtr))
            {
                for (int i = sIdx; i <= eIdx && i < _owner._textBlocks.Count; i++)
                {
                    var tb = _owner._textBlocks[i];
                    if (!tb.IsVisible) continue;
                    var p0 = i == sIdx ? sPtr : tb.ContentStart;
                    var p1 = i == eIdx ? ePtr : tb.ContentEnd;
                    DrawTextRange(dc, tb, p0, p1, selBrush);
                }
            }

            if (_owner._findTb is { IsVisible: true } ftb && _owner._findLength > 0)
            {
                var (p0, p1) = GetPointersByOffset(ftb, _owner._findStart, _owner._findLength);
                if (p0 != null && p1 != null)
                {
                    var findBrush = new SolidColorBrush(Color.FromArgb(145, 255, 190, 50));
                    findBrush.Freeze();
                    DrawTextRange(dc, ftb, p0, p1, findBrush);
                }
            }
        }

        Brush CreateSelectionBrush()
        {
            var color = Theme.Current == Theme.Dark
                ? Color.FromArgb(95, 123, 149, 255)
                : Color.FromArgb(85, 91, 124, 255);
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        void DrawTextRange(DrawingContext dc, TextBlock tb, TextPointer p0, TextPointer p1, Brush brush)
        {
            if (p0.CompareTo(p1) >= 0) return;

            Geometry? clip = null;
            if (FindAncestorScrollViewer(tb) is { } sv && sv != null)
            {
                try
                {
                    var svRect = sv.TransformToAncestor(_owner._panel)
                        .TransformBounds(new Rect(0, 0, sv.ViewportWidth > 0 ? sv.ViewportWidth : sv.ActualWidth, sv.ActualHeight));
                    clip = new RectangleGeometry(svRect);
                }
                catch { }
            }
            if (clip != null) dc.PushClip(clip);

            try
            {
                var cur = p0;
                int guard = 0;
                while (cur != null && cur.CompareTo(p1) < 0 && guard++ < 200)
                {
                    Rect rStart;
                    try { rStart = cur.GetCharacterRect(LogicalDirection.Forward); }
                    catch { break; }
                    if (rStart.IsEmpty) break;

                    TextPointer? nextLine = null;
                    int moved = 0;
                    try { nextLine = cur.GetLineStartPosition(1, out moved); }
                    catch { }

                    if (nextLine == null || moved != 1 || nextLine.CompareTo(p1) >= 0)
                    {
                        Rect rEnd;
                        try { rEnd = p1.GetCharacterRect(LogicalDirection.Backward); }
                        catch { break; }
                        if (!rEnd.IsEmpty)
                        {
                            var localRect = new Rect(
                                Math.Min(rStart.Left, rEnd.Left),
                                Math.Min(rStart.Top, rEnd.Top),
                                Math.Max(2, Math.Abs(rEnd.Right - rStart.Left)),
                                Math.Max(rStart.Height, rEnd.Height));
                            DrawTransformedRect(dc, tb, localRect, brush);
                        }
                        break;
                    }

                    // 找当前行末尾：先尝试 nextLine 的 Backward 边界，否则回退前一个插入点
                    var rLineEnd = nextLine.GetCharacterRect(LogicalDirection.Backward);
                    if (rLineEnd.IsEmpty || Math.Abs(rLineEnd.Top - rStart.Top) >= rStart.Height)
                    {
                        var lineEnd = nextLine.GetNextInsertionPosition(LogicalDirection.Backward) ?? nextLine;
                        try { rLineEnd = lineEnd.GetCharacterRect(LogicalDirection.Forward); }
                        catch { break; }
                    }
                    double right = !rLineEnd.IsEmpty && Math.Abs(rLineEnd.Top - rStart.Top) < rStart.Height
                        ? Math.Max(rLineEnd.Right, rStart.Left)
                        : tb.ActualWidth;
                    var lineRect = new Rect(rStart.Left, rStart.Top, Math.Max(2, right - rStart.Left), rStart.Height);
                    DrawTransformedRect(dc, tb, lineRect, brush);

                    if (nextLine.CompareTo(cur) <= 0) break;
                    cur = nextLine;
                }
            }
            finally
            {
                if (clip != null) dc.Pop();
            }
        }

        void DrawTransformedRect(DrawingContext dc, TextBlock tb, Rect localRect, Brush brush)
        {
            if (localRect.IsEmpty || localRect.Width <= 0 || localRect.Height <= 0) return;
            try
            {
                var rect = tb.TransformToAncestor(_owner._panel).TransformBounds(localRect);
                dc.DrawRoundedRectangle(brush, null, rect, 2, 2);
            }
            catch { }
        }

        ScrollViewer? FindAncestorScrollViewer(DependencyObject d)
        {
            var cur = VisualTreeHelper.GetParent(d);
            while (cur != null && !ReferenceEquals(cur, _owner._panel))
            {
                if (cur is ScrollViewer sv) return sv;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }
    }
}
