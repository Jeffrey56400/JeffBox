using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using DataObjectPastingEventArgs = System.Windows.DataObjectPastingEventArgs;

namespace TodoApp;

public partial class MainWindow
{
    // ---------- 图片：插入 / 粘贴 ----------

    void InsertImageFor(TextBox box, Guid todoId)
    {
        var ofd = new OpenFileDialog
        {
            Filter = Loc.Get("FilterImage"),
            Title = Loc.Get("InsertImage"),
        };
        if (ofd.ShowDialog(this) != true) return;

        var stored = Attachments.AddCopy(todoId, ofd.FileName);
        if (stored == null)
        {
            ShowTrayWarning($"{Loc.Get("ImportFailed")} · {ofd.FileName}");
            return;
        }
        InsertMdImage(box, stored);
    }

    void InsertMdImage(TextBox box, string storedName)
    {
        var insert = $"\n![{Loc.Get("ImageAlt")}]({storedName})\n";
        var caret = box.CaretIndex;
        box.Text = box.Text.Insert(caret, insert);
        box.CaretIndex = caret + insert.Length;
        box.Focus();
    }

    /// <summary>右键粘贴：图片走与 Ctrl+V 相同的 PNG 优先/白底合成逻辑，文本放行默认行为</summary>
    void OnNotesPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox box) return;
        try
        {
            var id = ReferenceEquals(box, DetailNotesBox) && _detailVm != null
                ? _detailVm.Id
                : _newDraftId;
            if (TryPasteClipboardImage(box, id))
                e.CancelCommand(); // 已按图片插入，拦下默认的文本/格式粘贴
        }
        catch (Exception ex)
        {
            // 剪贴板异常时放行默认粘贴
            AppLog.Warn("Todo.Clipboard.OnNotesPaste", "Clipboard paste error", ex);
        }
    }

    /// <summary>Ctrl+V 直接处理：优先剪贴板 PNG 原始字节；位图走白底合成（DIB 丢 alpha 会存成黑色）</summary>
    void NotesBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (sender is not TextBox box) return;
        try
        {
            var id = ReferenceEquals(box, DetailNotesBox) && _detailVm != null
                ? _detailVm.Id
                : _newDraftId;
            if (TryPasteClipboardImage(box, id))
            {
                e.Handled = true;
                return;
            }
        }
        catch (Exception ex)
        {
            // 剪贴板被其他进程占用等 COM 异常：放行默认粘贴，不让应用崩溃
            AppLog.Warn("Todo.Clipboard.PreviewKeyDown", "Clipboard image check error", ex);
        }
        e.Handled = true;
        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                var txt = System.Windows.Clipboard.GetText();
                var caret = box.CaretIndex;
                var selLen = box.SelectionLength;
                box.Text = box.Text.Remove(caret, selLen).Insert(caret, txt);
                box.CaretIndex = caret + txt.Length;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Todo.Clipboard.PasteText", "Clipboard text paste error", ex);
        }
    }

    /// <summary>尝试把剪贴板内容作为图片插入；返回 false 表示剪贴板里没有图片，走文本粘贴</summary>
    bool TryPasteClipboardImage(TextBox box, Guid id)
    {
        // 1) 剪贴板自带 PNG 字节（浏览器/聊天工具复制图片常带），原样保存保真度最高
        var dataObj = System.Windows.Clipboard.GetDataObject();
        if (dataObj != null)
        {
            foreach (var fmt in new[] { "PNG", "image/png" })
            {
                if (dataObj.GetDataPresent(fmt))
                {
                    try
                    {
                        if (dataObj.GetData(fmt) is MemoryStream ms)
                        {
                            var bytes = ms.ToArray();
                            if (bytes.Length > 8)
                            {
                                var name = Attachments.AddCopyBytes(id, bytes, ".png");
                                if (name != null) InsertMdImage(box, name);
                                return name != null; // 写盘失败（磁盘满/只读）：不吞掉粘贴，放行默认行为
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Todo.Clipboard.Png", $"Failed reading clipboard {fmt}", ex);
                    }
                }
            }
        }

        // 2) 位图（截图工具等）：合成白底保存，避免透明区域变黑
        if (System.Windows.Clipboard.ContainsImage())
        {
            if (System.Windows.Clipboard.GetImage() is { } bmp)
            {
                var (name, blank) = SaveBitmapTo(id, bmp);
                if (name != null)
                {
                    if (blank)
                        ShowTrayWarning($"{Loc.Get("PasteBlankTitle")}: {Loc.Get("PasteBlankHint")}");
                    InsertMdImage(box, name);
                    return true;
                }
                return false; // 保存失败：不吞掉粘贴，放行默认行为
            }
            return true; // 有图但取不出来：不再当文本处理
        }

        // 3) 复制的图片文件（资源管理器多选）
        if (System.Windows.Clipboard.ContainsFileDropList())
        {
            var imgs = System.Windows.Clipboard.GetFileDropList().Cast<string>().Where(IsImageFile).ToList();
            if (imgs.Count > 0)
            {
                foreach (var file in imgs)
                {
                    var name = Attachments.AddCopy(id, file);
                    if (name != null) InsertMdImage(box, name);
                }
                return true;
            }
        }

        return false;
    }

    /// <summary>返回 (存储文件名, 是否为空白图)。空白 = 全透明或全白，多半是来源应用没给出有效图像数据</summary>
    (string? Name, bool Blank) SaveBitmapTo(Guid todoId, BitmapSource src)
    {
        try
        {
            var w = src.PixelWidth;
            var h = src.PixelHeight;
            if (w == 0 || h == 0) return (null, true);

            // 剪贴板 DIB 的 alpha 字节常常没被填（恒 0），而 RGB 是完好的。
            // 先检查：全透明但 RGB 有内容 → 丢弃 alpha 按不透明保存，否则整张图会“看不见”。
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);

            bool anyAlpha = false;
            bool anyRgb = false;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] != 0) anyAlpha = true;
                if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0) anyRgb = true;
                if (anyAlpha && anyRgb) break;
            }

            BitmapSource final;
            if (!anyAlpha && anyRgb)
            {
                // 假透明：BGR→RGB 重排为 24 位不透明图
                var rgb = new byte[w * h * 3];
                for (int i = 0, j = 0; i < pixels.Length; i += 4, j += 3)
                {
                    rgb[j] = pixels[i + 2];
                    rgb[j + 1] = pixels[i + 1];
                    rgb[j + 2] = pixels[i];
                }
                final = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, rgb, w * 3);
            }
            else
            {
                // 正常图：合成白底，保留真实透明区域的语义
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, w, h));
                    dc.DrawImage(src, new Rect(0, 0, w, h));
                }
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                final = rtb;
            }

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(final));
            using var ms = new MemoryStream();
            enc.Save(ms);

            // 空白检测：最终图全透明或全白 → 提示用户剪贴板里可能没有有效图像
            var check = new FormatConvertedBitmap(final, PixelFormats.Bgra32, null, 0);
            var checkBuf = new byte[w * h * 4];
            check.CopyPixels(checkBuf, w * 4, 0);
            bool blank = true;
            for (int i = 0; i < checkBuf.Length; i += 4)
            {
                bool transparent = checkBuf[i + 3] == 0;
                bool white = checkBuf[i] >= 250 && checkBuf[i + 1] >= 250 && checkBuf[i + 2] >= 250;
                if (!transparent && !white) { blank = false; break; }
            }

            return (Attachments.AddCopyBytes(todoId, ms.ToArray(), ".png"), blank);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Todo.Clipboard.SaveBitmap", $"Failed saving clipboard bitmap for {todoId}", ex);
            return (null, true);
        }
    }

    static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
    }
}
