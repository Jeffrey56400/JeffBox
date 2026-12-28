using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal readonly record struct PictureMark(Point From, Point To, bool Arrow);
internal sealed class SourcePicture
{
    internal const string Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif";
    internal string PathName { get; }
    readonly BitmapSource? _clip;
    readonly long _stamp;
    readonly long _length;
    string? _digest;
    internal long SourceBytes=>_length;
    internal double TargetAspect{get;set;}
    internal string Watermark{get;set;}="";
    internal string Signature()
    {
        if(_clip!=null)throw new InvalidDataException(T("请先将粘贴的图片保存为本地文件。","Save pasted images as files first."));
        return Decode(_=>_digest!);
    }
    internal Int32Rect Crop(int width,int height)
    {
        int w=width,h=height;
        if(TargetAspect>0 && double.IsFinite(TargetAspect))
        {
            if(width/(double)height>TargetAspect)w=Math.Max(1,(int)Math.Round(height*TargetAspect));
            else h=Math.Max(1,(int)Math.Round(width/TargetAspect));
        }
        return new((width-w)/2,(height-h)/2,w,h);
    }
    internal List<PictureMark> Marks { get; } = [];
    readonly Stack<PictureMark> _redo = new();
    internal bool CanRedo => _redo.Count != 0;
    internal void AddMark(PictureMark mark)
    {
        Marks.Add(mark);
        _redo.Clear();
    }
    internal bool ChangeMark(bool redo)
    {
        if (redo)
        {
            if (!_redo.TryPop(out var mark)) return false;
            Marks.Add(mark);
        }
        else
        {
            if (Marks.Count == 0) return false;
            _redo.Push(Marks[^1]);
            Marks.RemoveAt(Marks.Count - 1);
        }
        return true;
    }
    internal string Caption { get; set; } = "";
    internal SourcePicture(string file)
    {
        PathName = LocalPath(file);
        var info = new FileInfo(PathName);
        LocalFiles.Validate(PathName);
        _length = info.Length;
        _stamp = info.LastWriteTimeUtc.Ticks;
        if (_length > 96L * 1024 * 1024) throw new InvalidDataException(T("单图超过 96 MiB", "Image exceeds 96 MiB."));
    }
    internal SourcePicture(BitmapSource clip)
    {
        PathName = "";
        _clip = ToolRaster.Detach(clip);
    }
    public override string ToString() => PathName.Length == 0 ? T("剪贴板图片", "Clipboard image") : Path.GetFileName(PathName);

    T Decode<T>(Func<BitmapSource, T> select)
    {
        if (_clip != null) return select(_clip);
        LocalFiles.Validate(PathName);
        using var file = File.Open(PathName, FileMode.Open, FileAccess.Read, FileShare.Read);
        var info = new FileInfo(PathName);
        if (info.Length != _length || info.LastWriteTimeUtc.Ticks != _stamp) throw new IOException(Loc.Get("Box.Stale"));
        var fingerprint = FileStamp.Hash(file, null, default);
        var expected = Interlocked.CompareExchange(ref _digest, fingerprint, null);
        if (expected != null && expected != fingerprint) throw new IOException(Loc.Get("Box.Stale"));
        file.Position = 0;
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var source = decoder.Frames[0];
        ToolRaster.Check(source.PixelWidth, source.PixelHeight);
        return select(source);
    }
    internal BitmapSource Load() => _clip ?? Decode(ToolRaster.Detach);
    internal (int Width, int Height) Dimensions() => Decode(b=>{
        var area=Crop(b.PixelWidth,b.PixelHeight);
        return (area.Width,area.Height);
    });
}

internal static class ToolRaster
{
    internal static void Check(int width, int height)
    {
        if (width is < 1 or > 20000 || height is < 1 or > 20000 || (long)width * height > 32000000)
            throw new InvalidDataException(T("像素过大，请减小尺寸或图片数量。", "Too many pixels. Reduce image size or count."));
    }
    internal static BitmapSource Detach(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        Check(w, h);
        var pixels = new byte[w * h * 4];
        var normalized = source.Format == PixelFormats.Pbgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        normalized.CopyPixels(pixels, w * 4, 0);
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        bitmap.Freeze(); return bitmap;
    }

    internal static BitmapSource Render(int width, int height, Action<DrawingContext> paint)
    {
        Check(width, height);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) paint(dc);
        var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual); result.Freeze(); return result;
    }
    internal static void DrawMark(DrawingContext dc, PictureMark m, Rect area)
    {
        Point Map(Point p) => new(area.X + area.Width * p.X, area.Y + area.Height * p.Y);
        var from = Map(m.From); var to = Map(m.To);
        if (!m.Arrow)
        {
            var r = new Rect(from, to);
            dc.DrawRectangle(Brushes.Black, null, new Rect(Math.Floor(r.Left), Math.Floor(r.Top),
                Math.Ceiling(r.Right) - Math.Floor(r.Left), Math.Ceiling(r.Bottom) - Math.Floor(r.Top)));
            return;
        }
        var delta = from - to;
        if (delta.Length < 1) return;
        delta.Normalize();
        double size = Math.Clamp(Math.Max(area.Width, area.Height) / 180, 2, 16);
        var side = new Vector(-delta.Y, delta.X);
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(223, 62, 45)), size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(pen, from, to);
        dc.DrawLine(pen, to, to + delta * (size * 3.4) + side * (size * 2.25));
        dc.DrawLine(pen, to, to + delta * (size * 3.4) - side * (size * 2.25));
    }

    internal static BitmapSource Prepare(SourcePicture picture, int edge, bool white = false)
    {
        var source = picture.Load();
        int w = source.PixelWidth, h = source.PixelHeight;
        if (picture.Marks.Count > 0)
        {
            var original = source;
            source = Render(w, h, dc =>
            {
                var rect = new Rect(0, 0, w, h);
                dc.DrawImage(original, rect);
                foreach (var mark in picture.Marks.OrderBy(mark => !mark.Arrow)) DrawMark(dc, mark, rect);
            });
        }
        var area=picture.Crop(w,h);
        if(area.Width!=w || area.Height!=h)
        {
            var crop=new CroppedBitmap(source,area);crop.Freeze();
            source=crop;w=area.Width;h=area.Height;
        }
        double scale=edge<=0?1:Math.Min(1,edge/(double)Math.Max(w,h));
        if(scale!=1 || white)source=Resize(source,scale,white);
        if(string.IsNullOrWhiteSpace(picture.Watermark))return source;
        var flattened=source;
        w=flattened.PixelWidth;h=flattened.PixelHeight;
        return Render(w,h,dc=>
        {
            dc.DrawImage(flattened,new Rect(0,0,w,h));
            var font=Math.Clamp(Math.Min(w,h)*0.052,10,95);
            if(w<30 || h<20)throw new InvalidDataException(T("图片太小，无法添加水印。","Too small for a watermark."));
            var text=new FormattedText(picture.Watermark,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"),font,Brushes.White,1){MaxLineCount=1,MaxTextWidth=w-16,Trimming=TextTrimming.CharacterEllipsis};
            double pad=Math.Min(12,font*.28);
            var pos=new Point(w-text.Width-2*pad,h-text.Height-2*pad);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(158,0,0,0)),null,
                new Rect(pos.X-pad,pos.Y-pad,text.Width+2*pad,text.Height+2*pad),pad,pad);
            dc.DrawText(text,pos);
        });
    }
    static BitmapSource Resize(BitmapSource source, double scale, bool white)
    {
        int w = Math.Max(1, (int)Math.Round(source.PixelWidth * scale)), h = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
        var v = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
        using (var dc = v.RenderOpen())
        {
            var area = new Rect(0, 0, w, h);
            if (white) dc.DrawRectangle(Brushes.White, null, area);
            dc.DrawImage(source, area);
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bmp.Render(v); bmp.Freeze(); return bmp;
    }

    internal static BitmapSource Join(IReadOnlyList<SourcePicture> images, bool horizontal, int edge, CancellationToken token)
    {
        if (images.Count is 0 or > 40) throw new InvalidDataException(T("一次可拼接 1–40 张图片。", "Combine up to 40 images."));
        var sizes = images.Select(input => { token.ThrowIfCancellationRequested(); return input.Dimensions(); }).ToArray();
        int width = horizontal ? sizes.Sum(p => p.Width) : sizes.Max(p => p.Width);
        int height = horizontal ? sizes.Max(p => p.Height) : sizes.Sum(p => p.Height);
        double scale = edge <= 0 ? 1 : Math.Min(1, edge / (double)Math.Max(width, height));
        int resultWidth = Math.Max(1, (int)Math.Round(width * scale)), resultHeight = Math.Max(1, (int)Math.Round(height * scale));
        return Render(resultWidth, resultHeight, dc =>
        {
            int at = 0;
            for (int index = 0; index < images.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var size = sizes[index];
                int length = horizontal ? size.Width : size.Height;
                int start = (int)Math.Round(at * scale);
                int end = (int)Math.Round((at + length) * scale);
                int span = (int)Math.Round((horizontal ? size.Height : size.Width) * scale);
                if (end <= start || span < 1) throw new InvalidDataException(T("长边太小，请增大长边或减少图片。", "Increase the edge limit or use fewer images."));
                int w = horizontal ? end - start : span, h = horizontal ? span : end - start;
                var pic = Prepare(images[index], Math.Max(w, h));
                dc.DrawImage(pic, new Rect(horizontal ? start : 0, horizontal ? 0 : start, w, h));
                at += length;
            }
        });
    }
    internal static byte[] Encode(BitmapSource source, int jpegQuality = 0)
    {
        BitmapEncoder encoder = jpegQuality == 0 ? new PngBitmapEncoder() :
            new JpegBitmapEncoder { QualityLevel = Math.Clamp(jpegQuality, 1, 100) };
        using var buffer = new MemoryStream();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(buffer); return buffer.ToArray();
    }
    internal static byte[] Compress(BitmapSource source, int quality, int targetKb, CancellationToken token)
    {
        if (quality == 0) return Encode(source);
        var image = Resize(source, 1, true);
        for (int step = 0; step <= 12; step++)
        {
            token.ThrowIfCancellationRequested();
            byte[] current = Encode(image, quality);
            if (targetKb == 0 || current.Length <= targetKb * 1024L) return current;
            if (quality > 50) quality -= 10;
            else image = Resize(image, Math.Clamp(Math.Sqrt(targetKb * 1024d / current.Length) * .92, .25, .85), true);
        }
        throw new InvalidDataException(T("无法达到目标大小，请提高上限。", "Increase the target size."));
    }

    internal static BitmapImage Preview(byte[] contents)
    {
        using var data = new MemoryStream(contents);
        var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = data; bmp.EndInit(); bmp.Freeze(); return bmp;
    }
}

internal static class PictureGuide
{
    static void Text(DrawingContext dc, string text, double x, double y, int max, int width, int size, Brush ink)
    {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"),
            size, ink, 1)
        { MaxTextWidth = width, MaxLineCount = max, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(label, new Point(x, y));
    }

    internal static BitmapSource Page(SourcePicture source, string title, int index, int count)
    {
        var image = ToolRaster.Prepare(source, 1560, true);
        const int w = 1600, h = 1120;
        return ToolRaster.Render(w, h, dc =>
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            Text(dc, $"{index:00}  /  {count:00}", 56, 36, 1, 190, 28, Brushes.SteelBlue);
            Text(dc, title, 244, 30, 1, 1290, 36, Brushes.Black);
            var ratio = Math.Min(1472d / image.PixelWidth, 788d / image.PixelHeight);
            double width = image.PixelWidth * ratio, height = image.PixelHeight * ratio;
            dc.DrawImage(image, new Rect((w - width) / 2, 104 + (788 - height) / 2, width, height));
            dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(60, 934, 7, 104));
            Text(dc, source.Caption, 96, 924, 4, 1435, 30, Brushes.Black);
        });
    }

    // One flattened JPEG per landscape page, including captions and annotations.
    internal static void ExportPdf(string dest, IReadOnlyList<SourcePicture> steps, string title, CancellationToken token)
    {
        if (steps.Count == 0 || steps.Any(s => s.Caption.Length > 135 || s.Caption.ReplaceLineEndings("\n").Split('\n').Length > 4))
            throw new InvalidDataException(T("PDF 每步说明最多 135 字、4 行。", "Limit each PDF caption to 135 characters and four lines."));
        Create(dest, stream =>
        {
            var positions = new List<long> { 0 };
            void Put(string text) => stream.Write(Encoding.ASCII.GetBytes(text));
            void Object(int id, string body)
            {
                if (positions.Count != id) throw new InvalidOperationException();
                positions.Add(stream.Position);
                Put($"{id} 0 obj\n{body}");
            }
            Put("%PDF-1.4\n");
            Object(1, "<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            var pages = string.Join(" ", Enumerable.Range(0, steps.Count).Select(i => $"{3 + i * 3} 0 R"));
            Object(2, $"<< /Type /Pages /Kids [{pages}] /Count {steps.Count} >>\nendobj\n");
            for (int i = 0; i < steps.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var data = ToolRaster.Encode(Page(steps[i], title, i + 1, steps.Count), 92);
                int page = 3 + 3 * i;
                Object(page, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 800 560] /Resources << /XObject << /Im0 {page + 1} 0 R >> >> /Contents {page + 2} 0 R >>\nendobj\n");
                Object(page + 1, $"<< /Type /XObject /Subtype /Image /Width 1600 /Height 1120 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {data.Length} >>\nstream\n");
                stream.Write(data); Put("\nendstream\nendobj\n");
                const string paint = "q\n800 0 0 560 0 0 cm\n/Im0 Do\nQ\n";
                Object(page + 2, $"<< /Length {paint.Length} >>\nstream\n{paint}endstream\nendobj\n");
            }
            long start = stream.Position;
            Put($"xref\n0 {positions.Count}\n0000000000 65535 f \n");
            foreach (long offset in positions.Skip(1)) Put($"{offset:0000000000} 00000 n \n");
            Put($"trailer\n<< /Size {positions.Count} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
            token.ThrowIfCancellationRequested();
        });
    }

    internal static string ExportMarkdown(string folder, IReadOnlyList<SourcePicture> steps, string title, CancellationToken token)
    {
        string dest = Path.Combine(LocalPath(folder), NewName("guide", ""));
        LocalFiles.Validate(dest); ExpectNew(dest);
        using var batch = new ExportSet(dest);
        var b = new StringBuilder("# " + title.ReplaceLineEndings(" ") + Environment.NewLine);
        for (int i = 0; i < steps.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string leaf = $"step-{i + 1:000}.png";
            var bytes = ToolRaster.Encode(ToolRaster.Prepare(steps[i], 2400));
            batch.Write(leaf, bytes, "images");
            b.AppendLine().Append("## ").Append((i + 1).ToString("00")).Append("  ").AppendLine(steps[i].Caption.ReplaceLineEndings(" "))
                .AppendLine().AppendLine($"![{i + 1}](images/{leaf})");
        }
        string path = Path.Combine(dest, "guide.md");
        batch.Write("guide.md", new UTF8Encoding(false, true).GetBytes(b.ToString()));
        batch.Publish(token); return path;
    }
}
