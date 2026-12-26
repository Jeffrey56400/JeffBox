using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Clipboard = TodoApp.Services.AppClipboard;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;

namespace TodoApp.Views;

/// <summary>
/// Markdown 预览区文字划词选择与搜索高亮：
/// 支持虚拟化预览面板上的可见块跨段拖拽选区、Ctrl+C 复制、Ctrl+A 全选（含大文档全文复制）、
/// 右键复制以及 Ctrl+F 搜索命中的精确字符范围高亮。
/// </summary>
public sealed class MdPreviewSelection
{
    readonly FrameworkElement _host;
    readonly Func<string>? _fullTextProvider;
    Panel? _panel;
    PreviewAdorner? _adorner;
    readonly List<TextBlock> _textBlocks = new();
    readonly Action<string> _themeChangedHandler;
    bool _adorned;
    bool _themeHooked;

    bool _mouseDown;
    bool _dragging;
    bool _allDocumentSelected;
    Point _downPoint;

    int _anchorIdx = -1;
    TextPointer? _anchorPtr;
    int _activeIdx = -1;
    TextPointer? _activePtr;
    // 选区除快照索引外，还记录所在的 TextBlock 与其 DataContext（MdBlock）：
    // 虚拟化滚动会回收/复用容器并重建可见块快照，使用前必须校验，绝不把旧索引套到新快照上
    TextBlock? _anchorTb;
    MdBlock? _anchorBlock;
    TextBlock? _activeTb;
    MdBlock? _activeBlock;

    TextBlock? _findTb;
    MdBlock? _findBlock;
    int _findStart;
    int _findLength;

    public bool HasSelection =>
        _allDocumentSelected ||
        (IsRangeSelectionValid() && _anchorIdx >= 0 && _activeIdx >= 0 && _anchorPtr != null && _activePtr != null &&
         (!ReferenceEquals(_anchorTb, _activeTb) || _anchorPtr.CompareTo(_activePtr) != 0));

    public MdPreviewSelection(FrameworkElement host, Func<string>? fullTextProvider = null)
    {
        _host = host;
        _fullTextProvider = fullTextProvider;
        _themeChangedHandler = _ =>
        {
            if (HasSelection || _findTb != null)
                _host.Dispatcher.BeginInvoke(() => _adorner?.InvalidateVisual());
        };
        _host.Loaded += (_, _) =>
        {
            if (_themeHooked) return;
            _themeHooked = true;
            Theme.Changed += _themeChangedHandler;
        };
        _host.Unloaded += (_, _) =>
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            Theme.Changed -= _themeChangedHandler;
        };
    }

    public void AttachPanel(Panel panel)
    {
        if (ReferenceEquals(_panel, panel))
        {
            RefreshVisualTree();
            return;
        }
        if (_panel != null)
        {
            _panel.PreviewMouseLeftButtonDown -= OnMouseDown;
            _panel.PreviewMouseMove -= OnMouseMove;
            _panel.PreviewMouseLeftButtonUp -= OnMouseUp;
            _panel.LayoutUpdated -= OnPanelLayoutUpdated;
        }

        _panel = panel;
        _panel.Background ??= Brushes.Transparent;
        _adorner = new PreviewAdorner(this, _panel);
        _adorned = false;
        _panel.PreviewMouseLeftButtonDown += OnMouseDown;
        _panel.PreviewMouseMove += OnMouseMove;
        _panel.PreviewMouseLeftButtonUp += OnMouseUp;
        _panel.LayoutUpdated += OnPanelLayoutUpdated;
        RefreshVisualTree();
    }

    void OnPanelLayoutUpdated(object? sender, EventArgs e)
    {
        if (HasSelection || _findTb != null)
            _adorner?.InvalidateVisual();
    }

    public void RefreshVisualTree()
    {
        _textBlocks.Clear();
        if (_panel == null) return;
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
        bool had = HasSelection;
        ResetSelectionState();
        if (had) _adorner?.InvalidateVisual();
    }

    void ResetSelectionState()
    {
        _allDocumentSelected = false;
        _anchorIdx = -1;
        _activeIdx = -1;
        _anchorPtr = null;
        _activePtr = null;
        _anchorTb = null;
        _anchorBlock = null;
        _activeTb = null;
        _activeBlock = null;
    }

    /// <summary>
    /// 选区有效性校验：锚点/终点记录的 TextBlock 仍挂在预览面板下、DataContext 仍是同一个 MdBlock、
    /// 指针仍落在各自 TextBlock 的内容范围内。虚拟化滚动回收/复用容器后旧快照即告失效，
    /// 校验不过的选区一律清空，绝不复制无关文本。
    /// </summary>
    bool IsRangeSelectionValid()
    {
        if (_anchorTb == null || _activeTb == null || _anchorPtr == null || _activePtr == null) return false;
        if (_panel == null || !_panel.IsAncestorOf(_anchorTb) || !_panel.IsAncestorOf(_activeTb)) return false;
        if (!ReferenceEquals(_anchorTb.DataContext, _anchorBlock) ||
            !ReferenceEquals(_activeTb.DataContext, _activeBlock)) return false;
        try
        {
            if (_anchorPtr.CompareTo(_anchorTb.ContentStart) < 0 || _anchorPtr.CompareTo(_anchorTb.ContentEnd) > 0)
                return false;
            if (_activePtr.CompareTo(_activeTb.ContentStart) < 0 || _activePtr.CompareTo(_activeTb.ContentEnd) > 0)
                return false;
        }
        catch
        {
            return false;
        }
        return true;
    }

    public void ClearFindHighlight()
    {
        if (_findTb == null) return;
        _findTb = null;
        _findBlock = null;
        _findStart = 0;
        _findLength = 0;
        _adorner?.InvalidateVisual();
    }

    public Rect? HighlightBlockRange(FrameworkElement blockElement, int charOffset, int length)
    {
        // Image 块的纯文本口径（图片名）与渲染内容（成品图无文本 / 缺图占位文案）完全对不上，
        // 任何偏移定位都必然错位：直接返回 null，调用方降级为整块滚入视图；先清掉上一个命中的高亮
        if (blockElement.DataContext is MdBlock { Kind: MdBlockKind.Image })
        {
            ClearFindHighlight();
            return null;
        }

        RefreshVisualTree();
        if (_panel == null) return null;
        var targets = new List<TextBlock>();
        CollectTextBlocks(blockElement, targets);
        int remaining = charOffset;
        foreach (var tb in targets)
        {
            // 已完成任务的勾选符号（✓）是独立 TextBlock，但 GetBlockPlainText 口径不含它：
            // 跳过且不消费偏移，否则命中偏移整体左移、高亮画在错误的字符上
            if (Equals(tb.Tag, MarkdownLite.TaskCheckGlyphTag)) continue;
            var plainLen = GetPlainTextLength(tb);
            if (remaining < plainLen)
            {
                _findTb = tb;
                _findBlock = tb.DataContext as MdBlock;
                _findStart = remaining;
                _findLength = Math.Min(length, plainLen - remaining);
                EnsureAdornerAttached();
                _adorner?.InvalidateVisual();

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
                            return tb.TransformToAncestor(blockElement).TransformBounds(rect);
                        }
                    }
                    catch { }
                }
                return null;
            }
            remaining -= plainLen + 1;
        }
        return null;
    }

    public void SelectAll()
    {
        RefreshVisualTree();
        _allDocumentSelected = true;
        if (_textBlocks.Count > 0)
        {
            _anchorIdx = 0;
            _anchorTb = _textBlocks[0];
            _anchorBlock = _textBlocks[0].DataContext as MdBlock;
            _anchorPtr = _textBlocks[0].ContentStart;
            _activeIdx = _textBlocks.Count - 1;
            _activeTb = _textBlocks[^1];
            _activeBlock = _textBlocks[^1].DataContext as MdBlock;
            _activePtr = _textBlocks[^1].ContentEnd;
        }
        EnsureAdornerAttached();
        _adorner?.InvalidateVisual();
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
        catch (Exception ex)
        {
            AppLog.Error("MdPreviewCopy", ex);
            return false;
        }
    }

    public string GetSelectedText()
    {
        if (!HasSelection) return "";
        if (_allDocumentSelected && _fullTextProvider != null)
        {
            var full = _fullTextProvider();
            if (!string.IsNullOrEmpty(full)) return full;
        }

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
                sb.Append(AreInSameTableRow(_textBlocks[i - 1], tb) ? '\t' : '\n');
            sb.Append(part);
        }
        return sb.ToString();
    }

    void EnsureAdornerAttached()
    {
        if (_adorned || _panel == null || _adorner == null) return;
        var layer = AdornerLayer.GetAdornerLayer(_panel);
        if (layer == null) return;
        layer.Add(_adorner);
        _adorned = true;
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_panel == null) return;
        RefreshVisualTree();
        _mouseDown = true;
        _dragging = false;
        _downPoint = e.GetPosition(_panel);

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && _anchorTb != null)
        {
            _allDocumentSelected = false;
            if (HitText(_downPoint, out var idx, out var ptr))
            {
                _activeIdx = idx;
                _activeTb = _textBlocks[idx];
                _activeBlock = _activeTb.DataContext as MdBlock;
                _activePtr = ptr;
                EnsureAdornerAttached();
                _adorner?.InvalidateVisual();
                e.Handled = true;
            }
        }
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_panel == null || !_mouseDown || e.LeftButton != MouseButtonState.Pressed) return;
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
            _allDocumentSelected = false;
            _anchorIdx = aIdx;
            _anchorTb = _textBlocks[aIdx];
            _anchorBlock = _anchorTb.DataContext as MdBlock;
            _anchorPtr = aPtr;
            _activeIdx = aIdx;
            _activeTb = _anchorTb;
            _activeBlock = _anchorBlock;
            _activePtr = aPtr;
            _dragging = true;
            _panel.CaptureMouse();
        }

        if (HitText(pt, out var idx, out var ptr))
        {
            _activeIdx = idx;
            _activeTb = _textBlocks[idx];
            _activeBlock = _activeTb.DataContext as MdBlock;
            _activePtr = ptr;
            EnsureAdornerAttached();
            _adorner?.InvalidateVisual();
        }
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_panel == null || !_mouseDown) return;
        _mouseDown = false;
        if (_dragging)
        {
            _dragging = false;
            if (_panel.IsMouseCaptured) _panel.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        if (e.OriginalSource is FrameworkContentElement) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            ClearSelection();
    }

    bool HitText(Point panelPt, out int tbIndex, out TextPointer pointer)
    {
        tbIndex = -1;
        pointer = null!;
        if (_panel == null || _textBlocks.Count == 0) return false;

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

    /// <summary>
    /// 取当前快照内的规范化选区范围。先校验选区仍然有效（同一块、指针仍属于记录的 TextBlock），
    /// 再按 RefreshVisualTree 后的快照重定位索引——旧索引指向新快照会复制/绘制到无关块上，
    /// 校验失败或重定位不到时视为选区失效并清空。
    /// </summary>
    bool TryGetNormalizedRange(out int startIdx, out TextPointer startPtr, out int endIdx, out TextPointer endPtr)
    {
        startIdx = -1;
        startPtr = null!;
        endIdx = -1;
        endPtr = null!;
        if (!IsRangeSelectionValid())
        {
            ResetSelectionState();
            return false;
        }

        startIdx = _textBlocks.IndexOf(_anchorTb!);
        endIdx = _textBlocks.IndexOf(_activeTb!);
        if (startIdx < 0 || endIdx < 0)
        {
            ResetSelectionState();
            return false;
        }

        startPtr = _anchorPtr!;
        endPtr = _activePtr!;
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

    /// <summary>
    /// 渲染后的纯文本长度：按文本指针逐段累加 run 长度（与 GetPointersByOffset 的走法一致）。
    /// 不能用 TextRange.Text——它会把位于 TextBlock 开头的 Hyperlink 文本整个丢掉，
    /// 以可点击链接开头的块量出来就短了几个字符，之后的命中偏移会整体错位。
    /// </summary>
    static int GetPlainTextLength(TextBlock tb)
    {
        int len = 0;
        TextPointer? ptr = tb.ContentStart;
        while (ptr != null && ptr.CompareTo(tb.ContentEnd) < 0)
        {
            if (ptr.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                len += ptr.GetTextRunLength(LogicalDirection.Forward);
            else if (ptr.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                     ptr.GetAdjacentElement(LogicalDirection.Forward) is LineBreak)
                len++; // 与 TextRange.Text 口径一致：换行元素计 1 个字符
            ptr = ptr.GetNextContextPosition(LogicalDirection.Forward);
        }
        return len;
    }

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
        // 前进保障与迭代上限：遇到 0 长度文本 run（或异常符号序列）时
        // GetPositionAtOffset(0) 会原地踏步、left 减 0 不动，循环必须保证推进并有硬上限，否则挂死 UI 线程
        int guard = 0;
        while (cur != null && left > 0)
        {
            if (++guard > 10000) return null;
            if (cur.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                int runLen = cur.GetTextRunLength(LogicalDirection.Forward);
                if (runLen >= left)
                    return cur.GetPositionAtOffset(left, LogicalDirection.Forward);
                if (runLen <= 0)
                {
                    cur = cur.GetNextContextPosition(LogicalDirection.Forward);
                    continue;
                }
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
        readonly Panel _panel;

        public PreviewAdorner(MdPreviewSelection owner, Panel panel) : base(panel)
        {
            _owner = owner;
            _panel = panel;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var selBrush = CreateSelectionBrush();
            if (_owner._allDocumentSelected)
            {
                for (int i = 0; i < _owner._textBlocks.Count; i++)
                {
                    var tb = _owner._textBlocks[i];
                    if (tb.IsVisible)
                        DrawTextRange(dc, tb, tb.ContentStart, tb.ContentEnd, selBrush);
                }
            }
            else if (_owner.HasSelection && _owner.TryGetNormalizedRange(out var sIdx, out var sPtr, out var eIdx, out var ePtr))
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

            // 查找高亮同样要校验：容器被虚拟化复用后 DataContext 会换成别的块，
            // 校验不过就不画，避免把旧偏移画在新块文本上
            if (_owner._findTb is { IsVisible: true } ftb && _owner._findLength > 0 &&
                _panel.IsAncestorOf(ftb) && ReferenceEquals(ftb.DataContext, _owner._findBlock))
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

        static Brush CreateSelectionBrush()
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
            if (p0.CompareTo(p1) >= 0 || !_panel.IsAncestorOf(tb)) return;

            Geometry? clip = null;
            if (FindAncestorScrollViewer(tb) is { } sv)
            {
                try
                {
                    var svRect = sv.TransformToAncestor(_panel)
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
                var rect = tb.TransformToAncestor(_panel).TransformBounds(localRect);
                dc.DrawRoundedRectangle(brush, null, rect, 2, 2);
            }
            catch { }
        }

        ScrollViewer? FindAncestorScrollViewer(DependencyObject d)
        {
            var cur = VisualTreeHelper.GetParent(d);
            while (cur != null && !ReferenceEquals(cur, _panel))
            {
                if (cur is ScrollViewer sv) return sv;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }
    }
}
