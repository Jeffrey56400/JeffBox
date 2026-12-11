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

    internal void InsertMdImage(TextBox box, string storedName)
    {
        var insert = $"\n![{Loc.Get("ImageAlt")}]({storedName})\n";
        int start = box.SelectionStart;
        box.SelectedText = insert;
        box.Select(start + insert.Length, 0);
        box.Focus();
    }

    /// <summary>右键粘贴或原生粘贴命令：图片走 PNG 优先/白底合成逻辑，含文本复合剪贴板放行原生粘贴以保留撤销栈</summary>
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

    /// <summary>
    /// Ctrl+V / Shift+Insert：纯截图（无 CF_TEXT）时 WPF TextBox 默认 Paste CanExecute=false 不触发 DataObject.Pasting，
    /// 故在此兜底处理纯图片粘贴；一旦剪贴板含纯文本（含 Excel/WPS/PPT 文本+位图复合剪贴板），不置 Handled，
    /// 直接放行给 TextBox 原生粘贴以保留 Ctrl+Z 撤销栈且避免文字变贴图。
    /// </summary>
    void NotesBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!((e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) ||
              (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift)))
            return;
        if (sender is not TextBox box) return;
        try
        {
            var id = ReferenceEquals(box, DetailNotesBox) && _detailVm != null
                ? _detailVm.Id
                : _newDraftId;
            if (TryPasteClipboardImage(box, id))
                e.Handled = true;
        }
        catch (Exception ex)
        {
            // 剪贴板被其他进程占用等 COM 异常：放行默认粘贴，不让应用崩溃
            AppLog.Warn("Todo.Clipboard.PreviewKeyDown", "Clipboard image check error", ex);
        }
    }

    /// <summary>尝试把剪贴板内容作为图片插入；返回 false 表示剪贴板里应走原生文本粘贴</summary>
    bool TryPasteClipboardImage(TextBox box, Guid id)
    {
        // 1) 复制的图片文件（资源管理器多选图片文件优先按图片附件导入）
        if (System.Windows.Clipboard.ContainsFileDropList())
        {
            var imgs = System.Windows.Clipboard.GetFileDropList().Cast<string>().Where(IsImageFile).ToList();
            if (imgs.Count > 0)
            {
                bool anyInserted = false;
                foreach (var file in imgs)
                {
                    var name = Attachments.AddCopy(id, file);
                    if (name != null)
                    {
                        InsertMdImage(box, name);
                        anyInserted = true;
                    }
                }
                return anyInserted;
            }
        }

        // 2) 含文本的剪贴板（含 Excel/WPS/PPT 复制单元格时附带预览位图的复合格式）：优先放行原生文本粘贴
        if (System.Windows.Clipboard.ContainsText())
            return false;

        // 3) 剪贴板自带 PNG 字节（浏览器/聊天工具复制纯图片），原样保存保真度最高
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
                                return name != null;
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

        // 4) 位图（截图工具等）：合成白底保存，避免透明区域变黑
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
                return false;
            }
            return false;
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
            return (null, false);
        }
    }

    static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
    }
}
