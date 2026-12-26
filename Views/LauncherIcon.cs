using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TodoApp.Views;

/// <summary>Retain the original artwork and add a fine contour only for low-contrast silhouettes.</summary>
public sealed class LauncherIcon : Image
{
    sealed record Rim(BitmapSource? Image, bool OnDark = false, int Padding = 0);
    static readonly Rim None = new(null);
    static readonly ConditionalWeakTable<BitmapSource, Rim> Cache = new();

    // A theme change invalidates only the drawing, never the icon source or its layout.
    public static readonly DependencyProperty DarkSurfaceProperty = DependencyProperty.Register(nameof(DarkSurface),
        typeof(bool), typeof(LauncherIcon), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool DarkSurface { get => (bool)GetValue(DarkSurfaceProperty); set => SetValue(DarkSurfaceProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Source is BitmapSource { IsFrozen: true } source && RenderSize.Width > 0 && RenderSize.Height > 0)
        {
            var rim = Cache.GetValue(source, Analyze);
            if (rim.Image != null && rim.OnDark == DarkSurface)
            {
                double x = RenderSize.Width * rim.Padding / source.PixelWidth;
                double y = RenderSize.Height * rim.Padding / source.PixelHeight;
                dc.DrawImage(rim.Image, new Rect(-x, -y, RenderSize.Width + 2 * x, RenderSize.Height + 2 * y));
            }
        }
        base.OnRender(dc);
    }

    static Rim Analyze(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        if (w is < 1 or > 256 || h is < 1 or > 256) return None;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(w * h * 4);
        try
        {
            var bitmap = source.Format == PixelFormats.Bgra32 ? source :
                new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            bitmap.CopyPixels(pixels, w * 4, 0);

            int total = 0, dark = 0, bright = 0;
            for (int p = 0; p < w * h * 4; p += 4)
            {
                int a = pixels[p + 3];
                if (a < 24) continue;
                total += a;
                int luma = (54 * pixels[p + 2] + 183 * pixels[p + 1] + 19 * pixels[p]) >> 8;
                if (luma < 86) dark += a;
                if (luma > 207) bright += a;
            }
            if (total == 0 || Math.Max(dark, bright) * 4 < total * 3) return None;
            bool onDark = dark > bright;
            int pad = Math.Clamp((Math.Max(w, h) + 16) / 32, 1, 3);
            int width = w + 2 * pad, height = h + 2 * pad;
            byte[] contour = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int cx = x - pad, cy = y - pad;
                int center = cx < 0 || cx >= w || cy < 0 || cy >= h ? 0 : pixels[(cy * w + cx) * 4 + 3];
                if (center == 255) continue;
                int max = center;
                for (int dy = Math.Max(0, cy - pad); dy <= Math.Min(h - 1, cy + pad); dy++)
                for (int dx = Math.Max(0, cx - pad); dx <= Math.Min(w - 1, cx + pad); dx++)
                    max = Math.Max(max, pixels[(dy * w + dx) * 4 + 3]);
                if (max == center) continue;
                int i = (y * width + x) * 4;
                byte opacity = (byte)((max - center) * (onDark ? 185 : 132) / 255);
                contour[i + 3] = opacity;
                if (onDark) contour[i] = contour[i + 1] = contour[i + 2] = opacity;
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, contour, width * 4);
            image.Freeze();
            return new(image, onDark, pad);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException
                                   or System.IO.IOException or System.Runtime.InteropServices.COMException)
        {
            return None;
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }
}
