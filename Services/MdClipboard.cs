using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clipboard = TodoApp.Services.AppClipboard;

namespace TodoApp.Services;

/// <summary>
/// Markdown 剪贴板图片粘贴助手：
/// 保存图片到文档同级 assets/（未命名文档暂存草稿 assets/，另存为时自动迁移），
/// 并返回相对路径（assets/xxx.png）。支持 PNG 原始流优先、假透明 DIB 修复与空白图检测。
/// </summary>
public static class MdClipboard
{
    static readonly string[] ImageExts = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];

    public static string GetAssetsDir(string? docFilePath, string draftAssetsDir)
    {
        if (!string.IsNullOrWhiteSpace(docFilePath))
        {
            var dir = Path.GetDirectoryName(docFilePath);
            if (!string.IsNullOrEmpty(dir))
                return Path.Combine(dir, "assets");
        }
        return draftAssetsDir;
    }

    public static bool TryPasteImages(
        string? docFilePath,
        string draftAssetsDir,
        out List<string> relativePaths,
        out bool blankDetected)
    {
        relativePaths = new List<string>();
        blankDetected = false;

        // 1) 资源管理器复制的图片文件（即便剪贴板带文件路径文本也按图片插入）
        if (Clipboard.ContainsFileDropList())
        {
            var files = Clipboard.GetFileDropList().Cast<string>().Where(IsImageFile).ToList();
            if (files.Count > 0)
            {
                var assetsDir = GetAssetsDir(docFilePath, draftAssetsDir);
                foreach (var src in files)
                {
                    var rel = CopyImageToAssets(assetsDir, src);
                    if (rel != null) relativePaths.Add(rel);
                }
                return relativePaths.Count > 0;
            }
        }

        // 若剪贴板包含纯文本（例如从 Word/Excel/IDE 复制文本附带的位图），优先放行文本粘贴
        if (Clipboard.ContainsText())
            return false;

        // 2) 剪贴板自带 PNG 原始流（浏览器/聊天工具截图保真度最高）
        var dataObj = Clipboard.GetDataObject();
        if (dataObj != null)
        {
            foreach (var fmt in new[] { "PNG", "image/png" })
            {
                if (!dataObj.GetDataPresent(fmt)) continue;
                try
                {
                    if (dataObj.GetData(fmt) is MemoryStream ms)
                    {
                        var bytes = ms.ToArray();
                        if (bytes.Length > 8)
                        {
                            var assetsDir = GetAssetsDir(docFilePath, draftAssetsDir);
                            var rel = SaveBytesToAssets(assetsDir, bytes, ".png");
                            if (rel != null)
                            {
                                relativePaths.Add(rel);
                                return true;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error("MdClipboardPng", ex);
                }
            }
        }

        // 3) 位图（Win+Shift+S 等截图工具）：处理假透明 DIB 并合成白底
        if (Clipboard.ContainsImage())
        {
            BitmapSource? bmp = null;
            try
            {
                bmp = Clipboard.GetImage();
            }
            catch (Exception ex)
            {
                AppLog.Warn("MdClipboardImage", "Failed to get clipboard image", ex);
            }
            if (bmp != null)
            {
                var assetsDir = GetAssetsDir(docFilePath, draftAssetsDir);
                var (rel, blank) = SaveBitmapToAssets(assetsDir, bmp);
                blankDetected = blank;
                if (rel != null)
                {
                    relativePaths.Add(rel);
                    return true;
                }
                // 空白截图由调用方弹提示并取消默认粘贴；写盘/编码异常（rel==null && !blank）则不吞粘贴也不误报空白图
                return blank;
            }
            // 剪贴板声称有图片但取不到位图：放行默认粘贴，避免取消粘贴后无任何内容插入
            return false;
        }

        return false;
    }

    public static bool MigrateDraftAssets(string markdownText, string draftAssetsDir, string savedDocPath)
    {
        if (string.IsNullOrWhiteSpace(draftAssetsDir) || !Directory.Exists(draftAssetsDir) ||
            !markdownText.Contains("assets", StringComparison.OrdinalIgnoreCase)) return true;
        if (FsWalk.IsExistingLink(draftAssetsDir)) return false;
        var docDir = Path.GetDirectoryName(savedDocPath);
        if (string.IsNullOrEmpty(docDir)) return false;
        bool complete = true;

        string[] files;
        try
        {
            files = Directory.GetFiles(draftAssetsDir);
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdMigrateDraftAssetsEnum", $"Failed to enumerate {draftAssetsDir}", ex);
            return false;
        }

        var targetAssets = Path.Combine(docDir, "assets");
        foreach (var src in files)
        {
            try
            {
                var name = Path.GetFileName(src);
                if (!MdAssetCleaner.IsAssetReferenced(markdownText, docDir, Path.Combine(targetAssets, name)))
                    continue;
                if (FsWalk.IsExistingLink(targetAssets) || FsWalk.IsLink(src))
                    throw new IOException("Cannot migrate linked assets.");

                Directory.CreateDirectory(targetAssets);
                var dst = Path.Combine(targetAssets, name);
                if (FsWalk.IsExistingLink(dst)) throw new IOException("Cannot replace a linked image.");
                if (!File.Exists(dst)) File.Copy(src, dst, overwrite: false);
                if (MdFileIo.DiskDigest(src) != MdFileIo.DiskDigest(dst))
                    throw new IOException("Draft image does not match the destination.");
            }
            catch (Exception ex)
            {
                complete = false;
                AppLog.Warn("MdMigrateDraftAsset", $"Failed to migrate draft asset {src}", ex);
            }
        }
        return complete;
    }

    static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ImageExts.Any(e => ext.Equals(e, StringComparison.OrdinalIgnoreCase));
    }

    static string? CopyImageToAssets(string assetsDir, string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath)) return null;
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            var bytes = File.ReadAllBytes(sourcePath);
            return SaveBytesToAssets(assetsDir, bytes, ext);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdCopyImageToAssets", ex, sourcePath);
            return null;
        }
    }

    static string? SaveBytesToAssets(string assetsDir, byte[] data, string ext)
    {
        try
        {
            Directory.CreateDirectory(assetsDir);
            string name;
            string full;
            do
            {
                name = $"img-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}{ext}";
                full = Path.Combine(assetsDir, name);
            }
            while (File.Exists(full));

            AtomicFile.WriteAllBytes(full, data);
            return "assets/" + name;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdSaveBytesToAssets", ex, assetsDir);
            return null;
        }
    }

    static (string? RelPath, bool Blank) SaveBitmapToAssets(string assetsDir, BitmapSource src)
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

            // 全白/全透明空白图绝不落盘产生孤儿 PNG
            if (blank)
                return (null, true);

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(final));
            using var ms = new MemoryStream();
            enc.Save(ms);

            return (SaveBytesToAssets(assetsDir, ms.ToArray(), ".png"), false);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdSaveClipboardBitmap", ex, assetsDir);
            return (null, false);
        }
    }
}
