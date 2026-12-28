using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed class MarkSurface : FrameworkElement
{
    internal SourcePicture? Source { get; private set; }
    internal BitmapSource? Image { get; private set; }
    internal bool Arrow { get; set; }
    internal event Action? Changed;
    Rect _area;
    Point? _start;
    Point _last;
    double _zoom=1;
    Point? _drag;
    Vector _offset;
    internal void Zoom(double delta)
    {
        _zoom=delta==0?1:Math.Clamp(_zoom*delta,.45,10);
        if(delta==0)_offset=default;
        InvalidateVisual();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if(Keyboard.Modifiers==ModifierKeys.Control && Image!=null)
        {Zoom(e.Delta>0?1.22:1/1.22);e.Handled=true;}
        else base.OnMouseWheel(e);
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if(Image==null || _start!=null || !CaptureMouse())return;
        _drag=e.GetPosition(this);Cursor=Cursors.ScrollAll;e.Handled=true;
    }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if(_drag==null)return;
        ReleaseMouseCapture();e.Handled=true;
    }

    internal MarkSurface()
    {
        Height = 236;
        Margin = new Thickness(0, 0, 8, 8);
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }

    internal void Load(SourcePicture? source)
    {
        _start = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Zoom(0);Source = source;
        Image = null;
        InvalidateVisual();
        if (source != null) Image = source.Load();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(Theme.Brush("Surface2"), null, new Rect(RenderSize), 9, 9);
        if (Image == null || Source == null || ActualWidth <= 4 || ActualHeight <= 4) return;
        double scale = Math.Min((ActualWidth - 4) / Image.PixelWidth, (ActualHeight - 4) / Image.PixelHeight);
        double w = Image.PixelWidth * scale*_zoom, h = Image.PixelHeight * scale*_zoom;
        double dx=Math.Max(0,(w-ActualWidth)/2),dy=Math.Max(0,(h-ActualHeight)/2);
        _offset=new(Math.Clamp(_offset.X,-dx,dx),Math.Clamp(_offset.Y,-dy,dy));
        _area = new Rect((ActualWidth-w)/2+_offset.X,(ActualHeight-h)/2+_offset.Y,w,h);
        dc.DrawImage(Image, _area);
        foreach (var mark in Source.Marks.OrderBy(m => !m.Arrow)) ToolRaster.DrawMark(dc, mark, _area);
        if (_start is Point p) ToolRaster.DrawMark(dc, new(p, _last, Arrow), _area);
        if (Source.TargetAspect > 0)
        {
            var cut = Source.Crop(Image.PixelWidth, Image.PixelHeight);
            double sx = _area.Width / Image.PixelWidth, sy = _area.Height / Image.PixelHeight;
            var kept = new Rect(_area.X + cut.X*sx, _area.Y + cut.Y*sy, cut.Width*sx, cut.Height*sy);
            var shade = new SolidColorBrush(Color.FromArgb(132, 8, 13, 23));
            dc.DrawGeometry(shade, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(_area), new RectangleGeometry(kept)));
            dc.DrawRectangle(null, new Pen(Theme.Brush("Accent"), 1.5), kept);
        }
    }

    Point Relative(Point p) => new(Math.Clamp((p.X - _area.Left) / _area.Width, 0, 1), Math.Clamp((p.Y - _area.Top) / _area.Height, 0, 1));
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_drag!=null || Image == null || !_area.Contains(e.GetPosition(this)) || _area.Width <= 0 || _area.Height <= 0) return;
        if (!CaptureMouse()) return;
        _start = _last = Relative(e.GetPosition(this));
        e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(_drag is Point from && IsMouseCaptured)
        {
            var next=e.GetPosition(this);_offset+=next-from;_drag=next;InvalidateVisual();e.Handled=true;return;
        }
        if (_start == null || !IsMouseCaptured) return;
        _last = Relative(e.GetPosition(this)); InvalidateVisual();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_start is not Point start || Source == null) return;
        _last = Relative(e.GetPosition(this));
        if (Arrow ? (_last - start).Length > .002 : Math.Abs(_last.X - start.X) > .001 && Math.Abs(_last.Y - start.Y) > .001)
        {
            Source.AddMark(new(start, _last, Arrow));
            Changed?.Invoke();
        }
        _start = null; ReleaseMouseCapture(); InvalidateVisual();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) { _start=null;_drag=null;Cursor=Cursors.Cross; InvalidateVisual(); }
}

internal sealed partial class ToolPage
{
    internal static Task<T> OnSta<T>(Func<T> fn, CancellationToken token)
    {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { token.ThrowIfCancellationRequested(); source.SetResult(fn()); }
            catch (OperationCanceledException) { source.TrySetCanceled(token); }
            catch (Exception ex) { source.TrySetException(ex); }
            finally { System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        })
        { IsBackground = true, Name = "JeffBox local media" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return source.Task;
    }

    partial void BuildImages(string id)
    {
        if (id is not ("Images" or "Guide")) return;
        bool guide = id == "Guide";
        var gallery = new List<SourcePicture>();
        var current = Combo(L("选择图片", "Image"), Array.Empty<object>());
        var strip=new GuideStrip();
        _dispose.Add(strip.Dispose);
        var aspect=Combo(L("居中裁切","Crop"),[L("保留原比例","Original"),"1:1","4:3","16:9","3:4","9:16"],133);
        var watermark=Input(L("文字水印","Watermark"),max:60);
        var surface = new MarkSurface { Arrow = guide };
        var prompt = Label("", 12, false, "TextSub");
        prompt.HorizontalAlignment = HorizontalAlignment.Center; prompt.VerticalAlignment = VerticalAlignment.Center; prompt.IsHitTestVisible = false;
        prompt.Text = L("拖入图片，或从剪贴板粘贴", "Drop images or paste a picture");
        var canvas = new Grid { Children = { surface, prompt } };
        var arrows = Check(L("绘制箭头", "Draw arrows"), guide);
        arrows.Click += (_, _) => surface.Arrow = arrows.IsChecked == true;
        var caption = Input(L("本步说明", "Caption"), max: 135);
        var title = Input(L("说明标题", "Guide title"), L("操作说明", "Step guide"), max: 52);
        var size = Input(L("长边像素", "Long side px"), "1920", 104);
        var kind = Combo(L("格式", "Format"), ["PNG", "JPEG"], 103);
        var quality = Input(L("JPEG 质量", "JPEG quality"), "86", 92);
        var target = Input(L("目标 KiB", "Target KiB"), "0", 95);
        var arrangement = Combo(L("输出方式", "Output"), [L("分别导出", "Separate"), L("纵向拼图", "Vertical"), L("横向拼图", "Horizontal")], 132);
        var result = Hint("");
        var dimensions = Hint("");
        var undoMark = Btn(L("撤销标注","Undo mark"),()=>{},id:"UndoMark");
        var redoMark = Btn(L("重做","Redo"),()=>{},id:"RedoMark");
        double Ratio()=>aspect.SelectedIndex switch{1=>1,2=>4d/3,3=>16d/9,4=>.75,5=>9d/16,_=>0};
        void RefreshMarks()
        {
            var picture=surface.Source;
            undoMark.IsEnabled=picture?.Marks.Count>0;
            redoMark.IsEnabled=picture?.CanRedo==true;
            dimensions.Visibility=Vis(picture!=null && surface.Image!=null);
            if (picture==null || surface.Image==null) return;
            picture.TargetAspect=guide ? 0 : Ratio();
            var cut=picture.Crop(surface.Image.PixelWidth,surface.Image.PixelHeight);
            int covered=picture.Marks.Count(m=>!m.Arrow), marked=picture.Marks.Count-covered;
            dimensions.Text=$"{current.SelectedIndex+1} / {gallery.Count}     {cut.Width} × {cut.Height}   ·   "+
                L($"遮挡 {covered}   箭头 {marked}",$"Covers {covered}   Arrows {marked}");
            dimensions.ToolTip=picture.PathName;
            surface.InvalidateVisual();
        }
        var preview = new Image { Stretch = Stretch.Uniform, MaxHeight = 310 };
        Action? clearPage = null;
        void Invalidate() { preview.Source = null; result.Text = ""; clearPage?.Invoke(); RefreshMarks(); }
        bool edited = false;
        undoMark.Click+=(_,_)=>Safe(()=>ChangeMark(false));
        redoMark.Click+=(_,_)=>Safe(()=>ChangeMark(true));
        _draft = () => gallery.Count > 0 && edited;
        title.TextChanged += (_, _) => edited = true;
        LocalizeDefault(title, () => gallery.Count == 0 && !edited, value => { title.Text = value; edited = false; });
        surface.Changed+=()=>{edited=true;strip.Update(surface.Source,surface.Image);Invalidate();};
        strip.Pick+=at=>current.SelectedIndex=at;
        strip.Reorder+=(from,to)=>Safe(()=>{
            var item=gallery[from];gallery.RemoveAt(from);gallery.Insert(to,item);edited=true;Display(to);
        });
        void Display(int pos)
        {
            current.ItemsSource = gallery.ToArray();
            current.SelectedIndex = gallery.Count == 0 ? -1 : Math.Clamp(pos, 0, gallery.Count - 1);
            if(guide)strip.Display(gallery,current.SelectedIndex);
            Invalidate();
        }
        void Import(IEnumerable<SourcePicture> pictures)
        {
            int at = gallery.Count;
            var extra = pictures.ToList();
            if (at + extra.Count > 100) throw new InvalidDataException(L("每批最多 100 张。", "Up to 100 pictures."));
            if (extra.Count == 0) return;
            gallery.AddRange(extra);
            Display(at);
        }
        void Paste()
        {
            if (AppClipboard.GetImage() is { } bmp) Import([new SourcePicture(bmp)]);
            else throw new InvalidDataException(L("剪贴板中没有图片", "Clipboard does not contain an image."));
        }
        void Move(int step)
        {
            int at = current.SelectedIndex, next = at + step;
            if (at < 0 || next < 0 || next >= gallery.Count) return;
            (gallery[next], gallery[at]) = (gallery[at], gallery[next]);
            edited = true; Display(next);
        }
        void ChangeMark(bool redo)
        {
            if (current.SelectedItem is not SourcePicture p || !p.ChangeMark(redo)) return;
            edited=true;
            strip.Update(p,surface.Image);
            Invalidate();
        }
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.FocusedElement is TextBox || Keyboard.Modifiers!=ModifierKeys.Control || e.Key is not (Key.Z or Key.Y))return;
            e.Handled=true;
            if(!Running)ChangeMark(e.Key==Key.Y);
        };
        SourcePicture Picture() => current.SelectedItem as SourcePicture ?? throw new InvalidDataException(L("请先选择图片。", "Select a picture."));
        current.SelectionChanged += (_, _) => Safe(() =>
        {
            var pic = current.SelectedItem as SourcePicture;
            prompt.Visibility = Vis(pic == null);
            caption.Text = pic?.Caption ?? "";
            surface.Load(pic);strip.Select(current.SelectedIndex);Invalidate();
            if (pic != null) Say($"{current.SelectedIndex + 1} / {gallery.Count}  ·  {surface.Image?.PixelWidth} × {surface.Image?.PixelHeight}  ·  {pic}");
        });
        caption.TextChanged += (_, _) => { if (current.SelectedItem is SourcePicture p && p.Caption != caption.Text) { edited = true; p.Caption = caption.Text; } };
        void Options()
        {
            quality.IsEnabled = target.IsEnabled = kind.SelectedIndex == 1;
            Invalidate();
        }
        kind.SelectionChanged += (_, _) => Options();
        arrangement.SelectionChanged += (_, _) => Invalidate();
        foreach (var box in new[] { size, quality, target }) box.TextChanged += (_, _) => Invalidate();
        Options();
        BindDrop(this, (paths, _) => Import(paths.Select(p => new SourcePicture(p))));
        var buttons = Row(Btn(L("添加图片", "Add images"), () => Import(PickMany(SourcePicture.Filter).Select(p => new SourcePicture(p))), true),
            Btn(L("粘贴图片", "Paste image"), Paste), Btn(L("移除本张", "Remove"), () =>
            {
                int at = current.SelectedIndex; if (at < 0) return;
                if ((gallery[at].Marks.Count != 0 || !string.IsNullOrEmpty(gallery[at].Caption)) &&
                    !Confirm(L("移除此图和对应标注？", "Remove this picture and its annotations?"))) return;
                gallery.RemoveAt(at); if (gallery.Count == 0) edited = false; Display(at);
            }), arrows, undoMark, redoMark);
        buttons.Children.Add(Btn("−",()=>surface.Zoom(.8)));
        buttons.Children.Add(Btn("+",()=>surface.Zoom(1.25)));
        buttons.Children.Add(Btn(L("适应","Fit"),()=>surface.Zoom(0)));
        RefreshMarks();
        _languageChanged+=RefreshMarks;
        if (guide) Add(Field(L("标题", "Title"), title),strip);
        Add(buttons, Line(current, Btn(L("上移", "Up"), () => Move(-1)), Btn(L("下移", "Down"), () => Move(1))),
            Hint(L("拖动遮挡或绘箭头 · Ctrl+滚轮缩放 · 右键平移。导出前请预览核对遮挡范围。",
                "Drag to cover an area. Enable arrows to point at a detail. Marks are flattened on export.")),
            canvas, dimensions);
        if (guide)
        {
            var page=new Image{Stretch=Stretch.Uniform,MaxHeight=370};
            void ClearPage()=>page.Source=null;
            title.TextChanged+=(_,_)=>ClearPage();caption.TextChanged+=(_,_)=>ClearPage();
            clearPage=ClearPage;
            _leave=ClearPage;
            current.SelectionChanged+=(_,_)=>ClearPage();surface.Changed+=ClearPage;
            Add(Field(L("本步说明", "Step caption"), caption),Row(
                WorkBtn(L("整页预览","Page preview"),async token=>{
                    var selected=Picture();int at=current.SelectedIndex;string name=title.Text;
                    page.Source=await OnSta(()=>PictureGuide.Page(selected,name,at+1,gallery.Count),token);
                    _=Dispatcher.BeginInvoke(new Action(()=>page.BringIntoView()));
                    Say(L("当前页","Page")+" "+(at+1)+" / "+gallery.Count);
                },id:"GuidePreview"),
                WorkBtn(L("保存草稿","Save draft"),async token=>{
                    if(gallery.Count==0)throw new InvalidDataException(Loc.Get("Box.Empty"));
                    if(!Confirm(L("草稿保留原图路径和标注，适合本机继续编辑。分享请用导出。","Drafts include source paths and marks. Export for sharing."))){Say(Loc.Get("Cancel"));return;}
                    if(SavePath(ToolFiles.NewName("steps",".jbguide"),"JeffBox|*.jbguide") is not string file){Say(Loc.Get("Cancel"));return;}
                    string name=title.Text;
                    await OnSta(()=>{GuideDraft.Save(file,name,gallery,token);return true;},token);
                    edited=false;Say(file);
                }),
                WorkBtn(L("打开草稿","Load draft"),async token=>{
                    if(PickMany("JeffBox|*.jbguide",false).FirstOrDefault() is not string file){Say(Loc.Get("Cancel"));return;}
                    var draft=await Task.Run(()=>GuideDraft.Read(file),token);
                    if(!Confirm(L("载入以下原图，替换当前步骤？","Replace these steps with the following source images?")+Environment.NewLine+
                        string.Join(Environment.NewLine,draft.Steps.Select(s=>s.Source)))){Say(Loc.Get("Cancel"));return;}
                    var loaded=await OnSta(()=>draft.Load(token),token);
                    token.ThrowIfCancellationRequested();
                    gallery.Clear();gallery.AddRange(loaded);title.Text=draft.Title;Display(0);edited=false;
                    Say(L("已核对并载入","Verified and opened")+" · "+gallery.Count);
                })), Row(
                WorkBtn(L("导出 PDF", "Export PDF"), async token =>
                {
                    _ = Picture();
                    var file = SavePath(ToolFiles.NewName("guide", ".pdf"), "PDF|*.pdf");
                    if (file == null) { Say(Loc.Get("Cancel")); return; }
                    var name = title.Text;
                    await OnSta(() => { PictureGuide.ExportPdf(file, gallery, name, token); return true; }, token);
                    edited = false; Exported(file); Say(file);
                }, true, "GuidePdf"),
                WorkBtn(L("导出 Markdown 和配图", "Export Markdown and images"), async token =>
                {
                    _ = Picture();
                    if (Folder() is not string dir) { Say(Loc.Get("Cancel")); return; }
                    string name = title.Text;
                    string path = await OnSta(() => PictureGuide.ExportMarkdown(dir, gallery, name, token), token);
                    edited = false; Exported(path); Say(path);
                })),page);
        }
        else
        {
            async Task Output(int mode, CancellationToken token)
            {
                var photo=Picture();
                double ratio=Ratio();
                foreach(var item in gallery){item.TargetAspect=ratio;item.Watermark=watermark.Text.Trim();}
                int max = Number(size, 1, 20000);
                bool jpg = kind.SelectedIndex == 1;
                int q = jpg ? Number(quality, 1, 100) : 0, kb = jpg ? Number(target, 0, 99000) : 0;
                int join = arrangement.SelectedIndex;
                string ext = jpg ? ".jpg" : ".png";
                var images = mode == 2 && join == 0 ? gallery.ToArray() : [photo];
                string? single = null, folder = null;
                if(mode==2 && gallery.Any(p=>p.Marks.Any(m=>!m.Arrow)) &&
                    !Confirm(L("已将实色遮挡合入图片。请确认预览已完整遮住敏感区域后再导出。","Confirm that the preview fully covers all sensitive areas before exporting.")))
                {Say(Loc.Get("Cancel"));return;}
                if (mode == 2)
                {
                    if (images.Length == 1) single = SavePath(ToolFiles.NewName("image", ext), jpg ? "JPEG|*.jpg" : "PNG|*.png");
                    else if (Folder() is string parent) folder = Path.Combine(parent, ToolFiles.NewName("images", ""));
                    if (single == null && folder == null) { Say(Loc.Get("Cancel")); return; }

                }
                var output = await OnSta(() =>
                {
                    using var batch = folder == null ? null : new ExportSet(folder);
                    byte[]? first = null;
                    long total = 0;
                    for (int i = 0; i < images.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var frame = join == 0 ? ToolRaster.Prepare(images[i], max) : ToolRaster.Join(gallery, join == 2, max, token);
                        byte[] bytes = ToolRaster.Compress(frame, q, kb, token);
                        first ??= bytes; total += bytes.Length;
                        if (mode == 2)
                        {
                            token.ThrowIfCancellationRequested();
                            if (batch != null) batch.Write($"{i + 1:000}" + ext, bytes);
                            else ToolFiles.Create(single!, s => s.Write(bytes));
                        }
                    }
                    var final = ToolRaster.Preview(first!);
                    batch?.Publish(token);
                    return (image: final, total);
                }, token);
                preview.Source = output.image;
                if (mode == 0) _ = _owner.Dispatcher.BeginInvoke(new Action(() => preview.BringIntoView()));
                if (mode == 1) AppClipboard.SetImage(output.image);
                long originalBytes=(join==0?images.AsEnumerable():gallery).Sum(i=>i.SourceBytes);
                result.Text=$"{(join==0?images.Length:gallery.Count)}  ·  {output.image.PixelWidth} × {output.image.PixelHeight}  ·  "+
                    (originalBytes>0?ToolFiles.Size(originalBytes)+" → ":"")+ToolFiles.Size(output.total);
                if (mode == 2){
                    edited=false;
                    Exported(single!=null?[single]:Enumerable.Range(1,images.Length).Select(i=>Path.Combine(folder!,i.ToString("000")+ext)).ToArray());
                }
                Say(mode == 2 ? single ?? folder! : mode == 1 ? Loc.Get("Kit.Copy") : result.Text);
            }
            _leave=()=>{ if(preview.Source is BitmapSource b && (long)b.PixelWidth*b.PixelHeight>4_000_000) Invalidate(); };
            aspect.SelectionChanged+=(_,_)=>{Invalidate();edited=true;};
            watermark.TextChanged+=(_,_)=>{Invalidate();edited=true;};
            var settings=Stack(Row(Field(L("输出", "Output"), arrangement), Field(L("格式", "Format"), kind), Field(L("长边上限", "Max edge"), size),
                Field(L("质量 1–100", "Quality"), quality), Field(L("目标 KiB", "Target KiB"), target)),
                Line(Field(L("批量文字水印 · 可选","Watermark · optional"),watermark),Field(L("居中裁切","Center crop"),aspect)),
                Hint(L("目标为 0 时不限体积。遮挡后再裁切，导出前请用预览复核。","0 KiB removes the size cap. Check redactions and crop before exporting.")));
            var panel=new Expander{Header=L("导出设置 · 尺寸、裁切、水印","Export settings · size, crop, watermark"),
                IsExpanded=_owner.Width>=835,Content=settings,Margin=Gap};
            panel.SetResourceReference(Control.ForegroundProperty,"TextBody");
            Add(panel,
                Row(WorkBtn(L("预览结果", "Preview"), t => Output(0, t), false, "ImagePreview"), WorkBtn(L("复制结果", "Copy"), t => Output(1, t)),
                    WorkBtn(L("导出副本", "Export copies"), t => Output(2, t), true)), result, preview);
        }
        _activate = data =>
        {
            SourcePicture[] incoming=data?.Files is {Length:>0} files
                ? files.Select(p=>new SourcePicture(p)).ToArray()
                : data?.Picture is {} clip ? [new SourcePicture(clip)] : [];
            if(incoming.Length>100)throw new InvalidDataException(L("每批最多 100 张。","Up to 100 pictures."));
            if(incoming.Length>0 && gallery.Count>0)
            {
                var decision=Choose(L($"收到 {incoming.Length} 张图片，当前已有 {gallery.Count} 张。新建批次会移除当前列表和标注，原图保留。",
                    $"Incoming pictures: {incoming.Length}. Current pictures: {gallery.Count}. A new batch clears the current list and annotations. Original files are kept."),
                    L("新建批次","New batch"),L("追加到当前批次","Append"));
                if(decision==0){DeclineInput();return;}
                if(decision==1)
                {
                    if(edited && !Confirm(L("放弃当前未保存的修改并新建批次？","Discard unsaved changes and start a new batch?"))){DeclineInput();return;}
                    incoming[0].Load();
                    gallery.Clear();
                    title.Text=L("操作说明","Step guide");
                    watermark.Clear();
                    aspect.SelectedIndex=arrangement.SelectedIndex=0;
                    edited=false;
                }
            }
            if(incoming.Length>0)Import(incoming);
            if(data?.Recipe is {} plan && !guide){
                size.Text=plan.Edge.ToString();quality.Text=plan.Quality.ToString();target.Text=plan.TargetKb.ToString();kind.SelectedIndex=1;
            }
        };
    }
}
