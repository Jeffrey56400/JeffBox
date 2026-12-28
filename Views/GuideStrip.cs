using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TodoApp.Services;

namespace TodoApp.Views;

internal sealed class GuideStrip : ScrollViewer, IDisposable
{
    readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    readonly Dictionary<SourcePicture, BitmapSource> _thumbnails = [];
    readonly Dictionary<SourcePicture, Image> _slots = [];
    CancellationTokenSource? _work;
    Point _origin;
    SourcePicture? _drag;
    internal event Action<int>? Pick;
    internal event Action<int, int>? Reorder;
    internal GuideStrip()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        Visibility = Visibility.Collapsed;
        Content = _items; Margin = ToolUi.Gap;
    }
    static BitmapSource Frame(BitmapSource picture, PictureMark[] marks)
    {
        return ToolRaster.Render(94, 58, dc =>
        {
            double scale = Math.Min(94d / picture.PixelWidth, 58d / picture.PixelHeight);
            var w = picture.PixelWidth * scale; var h = picture.PixelHeight * scale;
            var rect = new Rect((94 - w) / 2, (58 - h) / 2, w, h);
            dc.DrawImage(picture, rect);
            foreach (var mark in marks.OrderBy(m => !m.Arrow)) ToolRaster.DrawMark(dc, mark, rect);
        });
    }
    internal void Update(SourcePicture? row, BitmapSource? source)
    {
        if (row == null) return;
        _thumbnails.Remove(row);
        if (!_slots.TryGetValue(row, out var slot)) return;
        slot.Source = null;
        if (source != null) slot.Source = _thumbnails[row] = Frame(source, row.Marks.ToArray());
    }
    internal void Select(int index)
    {
        for (int i = 0; i < _items.Children.Count; i++)
        {
            var button = (Button)_items.Children[i];
            button.SetResourceReference(Control.BackgroundProperty, i == index ? "SegCheckedBg" : "Card");
            button.SetResourceReference(Control.BorderBrushProperty, i == index ? "Accent" : "Line");
            if (i == index && button.IsVisible) button.BringIntoView();
        }
    }
    internal async void Display(IReadOnlyList<SourcePicture> rows, int selected)
    {
        CancelPending(); _items.Children.Clear(); _slots.Clear();
        foreach (var key in _thumbnails.Keys.Where(t => !rows.Contains(t)).ToList()) _thumbnails.Remove(key);
        Visibility = ToolUi.Vis(rows.Count >= 2);
        if (rows.Count < 2) { _thumbnails.Clear(); return; }
        using var cts = _work = new CancellationTokenSource();
        var token = cts.Token;
        try
        {
            var samples = rows.ToArray();
            for (int i = 0; i < samples.Length; i++)
            {
                var row = samples[i]; int index = i;
                var image = new Image { Width = 94, Height = 58, Stretch = Stretch.Uniform, Source = _thumbnails.GetValueOrDefault(row) };
                _slots[row] = image;
                var label = ToolUi.Label((i + 1).ToString("00"), 11, true, "Accent", new Thickness(4, 0, 0, 0));
                var btn = new Button
                {
                    Content = ToolUi.Stack(image, label),
                    Padding = new Thickness(3),
                    ToolTip = row.ToString(),
                    Margin = new Thickness(0, 0, 6, 3),
                    Style = ToolUi.StyleOf("ChipBtn"),
                    AllowDrop = true
                };
                System.Windows.Automation.AutomationProperties.SetName(btn, (i + 1) + " · " + row.ToString());
                btn.Click += (_, _) => Pick?.Invoke(index);
                btn.PreviewMouseLeftButtonDown += (_, e) => { _drag = row; _origin = e.GetPosition(btn); };
                btn.PreviewMouseMove += (_, e) =>
                {
                    if (_drag != row || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(btn) - _origin).Length < 6) return;
                    btn.ReleaseMouseCapture();
                    try { DragDrop.DoDragDrop(btn, new DataObject("JeffBox.Step", index), DragDropEffects.Move); }
                    finally { _drag = null; }
                };
                btn.PreviewDragOver += (_, e) => { e.Handled = true; e.Effects = _drag == null ? DragDropEffects.None : DragDropEffects.Move; };
                btn.PreviewDrop += (_, e) =>
                {
                    e.Handled = true;
                    int from = Array.IndexOf(samples, _drag);
                    if (from >= 0 && from != index) Reorder?.Invoke(from, index);
                };
                _items.Children.Add(btn);
            }
            Select(selected);
            foreach (var row in samples)
            {
                if (token.IsCancellationRequested) return;
                if (_thumbnails.ContainsKey(row)) continue;
                var marks = row.Marks.ToArray();
                try
                {
                    var bitmap = await ToolPage.OnSta(() => Frame(row.Load(), marks), token);
                    if (token.IsCancellationRequested) return;
                    if (!_thumbnails.ContainsKey(row) && _slots.TryGetValue(row, out var slot) && row.Marks.SequenceEqual(marks))
                        slot.Source = _thumbnails[row] = bitmap;
                }
                catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or NotSupportedException)
                {
                    if (token.IsCancellationRequested) return;
                    if (_slots.TryGetValue(row,out var slot)) slot.ToolTip = Loc.Get("Box.Missing");
                    AppLog.Warn("Guide.Preview","Could not read an individual source.",ex);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Warn("Guide.Preview", "Could not make preview.", ex); }
        finally { if (_work == cts) _work = null; }
    }
    void CancelPending() { _work?.Cancel(); _work = null; }
    public void Dispose()
    {
        CancelPending();
        _items.Children.Clear();
        _slots.Clear();
        _thumbnails.Clear();
        _drag = null;
    }
}
