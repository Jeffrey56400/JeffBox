using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed record PlotSeries(string Name, double?[] Values);
internal sealed record PlotTable(string[] Labels, PlotSeries[] Series)
{
    internal int Omitted { get; init; }
    internal int Extreme(int series, bool high)
    {
        int best=-1;
        var values=Series[series].Values;
        for(int i=0;i<values.Length;i++)
            if(values[i] is double v && (best<0 || (high ? v>values[best] : v<values[best])))best=i;
        return best;
    }

    internal int MissingAfter(int series,int selected)
    {
        var values=Series[series].Values;
        for(int i=1;i<=values.Length;i++)
        {
            int at=(selected+i)%values.Length;
            if(values[at]==null)return at;
        }
        return -1;
    }

    internal static PlotTable From(TextTable table, string fields)
    {
        if (table.Rows.Count is < 1 or > 600 || table.Headers.Length < 2)
            throw new InvalidDataException(L("第一列为标签，后面为数值，最多 600 行。", "Use labels then values, up to 600 rows."));
        string[] chosen = table.Headers.Contains(fields.Trim(),StringComparer.OrdinalIgnoreCase) ? [fields.Trim()] :
            fields.Split([',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        static bool Numeric(string s,out double value) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && Math.Abs(value)<=1e16;
        bool automatic=chosen.Length==0;
        if (automatic)
        {
            var headers=new List<string>();
            for(int col=1;col<table.Headers.Length && headers.Count<4;col++)
            {
                bool any=false,valid=true;
                foreach(var row in table.Rows)
                {
                    var cell=row[col].Trim();
                    if(cell.Length==0)continue;
                    if(!Numeric(cell,out _)){valid=false;break;}
                    any=true;
                }
                if(any && valid)headers.Add(table.Headers[col]);
            }
            if(headers.Count==0)throw new InvalidDataException(L("没有有效数值列，请检查数据。","No numeric series found. Check the data."));
            chosen=headers.ToArray();
        }
        if(chosen.Distinct(StringComparer.OrdinalIgnoreCase).Count() != chosen.Length)
            throw new InvalidDataException(L("数值列有重复，请只选择一次。","Select each value column only once."));
        if (chosen.Length > 4) throw new InvalidDataException(L("最多选择四列数值。", "Select up to four value columns."));
        var series = chosen.Select(name =>
        {
            int k = Array.FindIndex(table.Headers, h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (k < 1) throw new InvalidDataException(L("数值列不存在", "Missing numeric column") + " · " + name);
            var values = table.Rows.Select((r, i) =>
            {
                string text = r[k].Trim();
                if (text.Length == 0) return (double?)null;
                if (!Numeric(text,out var value))
                    throw new InvalidDataException(L("请核对数值", "Check numeric value") + $" · {name} · {i + 2}");
                return value;
            }).ToArray();
            if (values.All(v => v == null)) throw new InvalidDataException(name + " · " + Loc.Get("Box.Empty"));
            return new PlotSeries(name, values);
        }).ToArray();
        return new(table.Rows.Select(r => r[0]).ToArray(), series){Omitted=automatic?table.Headers.Length-1-series.Length:0};
    }

    internal string PointData(int index)
    {
        if ((uint)index >= Labels.Length) throw new ArgumentOutOfRangeException(nameof(index));
        var row = Series.Select(s => s.Values[index]?.ToString("G17",CultureInfo.InvariantCulture) ?? "")
            .Prepend(Labels[index]).ToArray();
        return new TextTable(Series.Select(s=>s.Name).Prepend(L("标签","Label")).ToArray(),[row]).Delimited(safe:true);
    }

    internal string Statistics()
    {
        var text=string.Join(Environment.NewLine,Series.Select((s,i)=>
        {
            var numbers=s.Values.OfType<double>().ToArray();
            string At(bool high)=>FilePreview.Shorten(Labels[Extreme(i,high)],24);
            return s.Name + "  ·  " + L($"最低 {numbers.Min():G6}（{At(false)}）  ·  最高 {numbers.Max():G6}（{At(true)}）  ·  均值 {numbers.Average():G6}  ·  缺失 {s.Values.Length-numbers.Length}",
                $"Low {numbers.Min():G6} ({At(false)})  ·  High {numbers.Max():G6} ({At(true)})  ·  Mean {numbers.Average():G6}  ·  Missing {s.Values.Length-numbers.Length}");
        }));
        return Omitted==0?text:text+Environment.NewLine+L($"自动选择数值列，另有 {Omitted} 列未绘制。","Auto-selected numeric series. "+Omitted+" columns omitted.");
    }

    internal BitmapSource Draw(string title, bool bars, string unit)
    {
        var values = Series.SelectMany(s => s.Values).OfType<double>().ToArray();
        double min = Math.Min(0, values.Min()), max = Math.Max(0, values.Max());
        if (max <= min) max = min + 1;
        const double l = 132, r = 1002, t = 126, b = 442;
        int total = Labels.Length;
        double pitch = (r - l) / total;
        double X(int i) => l + pitch * (i + .5);
        double Y(double value) => b - (b - t) * (value - min) / (max - min);
        var visual = new DrawingVisual();
        Brush ink = Theme.Brush("TextMain"), sub = Theme.Brush("TextSub"), bg = Theme.Brush("Card");
        var palette = new Brush[]{Theme.Brush("Accent"),new SolidColorBrush(Theme.IsDark?Colors.MediumTurquoise:Colors.Teal),
            new SolidColorBrush(Theme.IsDark?Colors.SandyBrown:Colors.SaddleBrown),new SolidColorBrush(Theme.IsDark?Colors.Plum:Colors.DarkOrchid)};
        using (var dc = visual.RenderOpen())
        {
            void Text(string s, double x, double y, double size, Brush brush, double width, TextAlignment align = TextAlignment.Left)
            {
                var formatted = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), size, brush, 1)
                { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = align };
                dc.DrawText(formatted, new Point(x, y));
            }
            dc.DrawRectangle(bg, null, new Rect(0, 0, 1040, 520));
            Text(title, 40, 22, 26, ink, 760);
            Text(unit, 810, 32, 16, sub, 190, TextAlignment.Right);
            for (int i = 0; i <= 4; i++)
            {
                double value = min + (max - min) * i / 4.0;
                dc.DrawLine(new Pen(Theme.Brush("Line"), 1), new Point(l, Y(value)), new Point(r, Y(value)));
                Text(value.ToString("G5", CultureInfo.InvariantCulture), 2, Y(value) - 12, 16, sub, l - 15, TextAlignment.Right);
            }
            dc.DrawLine(new Pen(sub, 1), new Point(l, Y(0)), new Point(r, Y(0)));
            int labels=Math.Min(8,total);
            for (int n=0;n<labels;n++)
            {
                int i=(int)Math.Round(n*(total-1d)/Math.Max(1,labels-1));
                Text(Labels[i], Math.Min(928, X(i) - 48), b + 16, 16, sub, 96, TextAlignment.Center);
            }
            if(Series.Any(s=>s.Values.Any(v=>v==null)))
                Text(L("空白值未计入均值，空心点标记缺失位置","Hollow markers indicate missing values. Averages exclude them."),l,486,14,sub,r-l);
            for (int j = 0; j < Series.Length; j++)
            {
                var s = Series[j];
                var stroke = palette[j];
                var pen = new Pen(stroke, 2.8);
                var missingPen=new Pen(stroke,1.4);
                dc.DrawRoundedRectangle(stroke, null, new Rect(45 + 242 * j, 80, 19, 7), 3, 3);
                Text(s.Name, 72 + 242 * j, 70, 17, sub, 200);
                Point? last = null;
                for (int i = 0; i < total; i++)
                {
                    if (s.Values[i] is not double v)
                    {
                        if(total<=100 || i==0 || s.Values[i-1]!=null)
                            dc.DrawEllipse(bg,missingPen,new Point(X(i)+(j-(Series.Length-1)*.5)*Math.Min(7,pitch/Series.Length),b+8),2.6,2.6);
                        last=null; continue;
                    }
                    var point = new Point(X(i), Y(v));
                    if (bars)
                    {
                        var width = pitch * .78 / Series.Length;
                        dc.DrawRectangle(stroke, null, new Rect(point.X - pitch * .39 + width * j, Math.Min(Y(0), point.Y),
                            width * .9, Math.Abs(Y(0) - point.Y)));
                    }
                    else
                    {
                        if (last is Point prior) dc.DrawLine(pen, prior, point);
                        if (total <= 40 || last == null || i == total - 1 || s.Values[i + 1] == null)
                            dc.DrawEllipse(stroke, null, point, 3.7, 3.7);
                        last = point;
                    }
                }
            }
        }
        var bitmap = new RenderTargetBitmap(1040, 520, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze(); return bitmap;
    }
}

internal sealed partial class ToolPage
{
    void Chart()
    {
        var title = Input(L("标题", "Title"), L("数据对比", "Comparison"), max: 80);
        var unit = Input(L("单位", "Units"), "", 110, max: 20);
        var fields = Input(L("数值列", "Value columns"));
        var input = Input(L("表格", "Table"), lines: 5, max: TextTable.MaxChars);
        var style = Combo(L("类型", "Style"), [L("折线图", "Line"), L("柱状图", "Columns")], 110);
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 455 };
        var marker = new Border { Width=1, Opacity=.7, IsHitTestVisible=false };
        marker.SetResourceReference(Border.BackgroundProperty,"Accent");
        var cursor = new Canvas { IsHitTestVisible=false, ClipToBounds=true, Children={marker} };
        var chart = new Grid { Children={image,cursor} };
        void FitChart() => chart.MaxHeight=Math.Clamp(_owner.ActualHeight-435,162,455);
        SizeChanged+=(_,_)=>FitChart();
        FitChart();
        var locked = Check(L("固定数据点","Pin point"));
        var stats = Hint("");
        BitmapSource? bitmap = null;
        bool modified=false,loading=false;
        _draft=()=>modified;
        LocalizeDefault(title, () => !modified && input.Text.Length == 0,
            value => { loading=true; title.Text=value; loading=false; });
        bool MayReplace()=>!modified || Confirm(L("放弃未导出的图表编辑？","Discard unexported chart edits?"));
        var inspect=Hint("");
        var point=new Slider{Minimum=0,Maximum=1,TickFrequency=1,IsSnapToTickEnabled=true,Margin=Gap};
        System.Windows.Automation.AutomationProperties.SetName(point,L("数据点","Data point"));
        PlotTable? plotted=null;
        var series=Combo(L("定位数值列","Inspect series"),Array.Empty<string>(),146);
        void Jump(bool? high)
        {
            if(plotted==null||series.SelectedIndex<0)return;
            int at=high==null ? plotted.MissingAfter(series.SelectedIndex,(int)point.Value) :
                plotted.Extreme(series.SelectedIndex,high.Value);
            if(at<0){Say(L("该列没有缺失值。","No missing values in this series."));return;}
            locked.IsChecked=true;
            point.Value=at;PointInfo(at);
            point.Focus();
            Say(inspect.Text);
            RevealResult(chart);
        }
        var markers=Row(series,Btn(L("最低","Low"),()=>Jump(false),id:"ChartLow"),
            Btn(L("最高","High"),()=>Jump(true),id:"ChartHigh"),
            Btn(L("下一处缺失","Next missing"),()=>Jump(null),id:"ChartMissing"));
        var pointBar=Stack(Line(inspect,locked,Btn(L("复制此点","Copy point"),()=>{
            if(plotted!=null)Copy(plotted.PointData((int)point.Value));
        })),point,markers);
        pointBar.Visibility=Visibility.Collapsed;
        void CursorAt(int index)
        {
            if(plotted==null || chart.ActualWidth<5 || chart.ActualHeight<5){marker.Visibility=Visibility.Collapsed;return;}
            double scale=Math.Min(chart.ActualWidth/1040,chart.ActualHeight/520);
            double x=(chart.ActualWidth-1040*scale)/2+(132+870*(index+.5)/plotted.Labels.Length)*scale;
            Canvas.SetLeft(marker,Math.Floor(x));Canvas.SetTop(marker,(chart.ActualHeight-520*scale)/2+126*scale);
            marker.Height=316*scale;marker.Visibility=Visibility.Visible;
        }
        chart.SizeChanged+=(_,_)=>CursorAt((int)point.Value);
        void PointInfo(int index)
        {
            if(plotted==null)return;
            var at=Math.Clamp(index,0,plotted.Labels.Length-1);
            CursorAt(at);
            inspect.Text=$"{at+1}/{plotted.Labels.Length}    "+plotted.Labels[at]+"    "+string.Join("    ",plotted.Series.Select(s=>s.Name+"  "+
                (s.Values[at]?.ToString("G6",CultureInfo.CurrentCulture)??L("缺失","Missing"))+" "+unit.Text));
        }
        point.ValueChanged+=(_,_)=>PointInfo((int)point.Value);
        void InspectPointer(System.Windows.Input.MouseEventArgs e)
        {
            if(plotted==null || image.ActualWidth<5 || image.ActualHeight<5)return;
            double width=Math.Min(image.ActualWidth,image.ActualHeight*2);
            double ratio=((e.GetPosition(image).X-(image.ActualWidth-width)/2)/width*1040-132)/870;
            point.Value=Math.Clamp((int)(ratio*plotted.Labels.Length),0,plotted.Labels.Length-1);
        }
        image.MouseMove+=(_,e)=>{if(locked.IsChecked!=true)InspectPointer(e);};
        image.MouseLeftButtonDown+=(_,e)=>{
            if(plotted==null)return;
            InspectPointer(e);locked.IsChecked=true;point.Focus();e.Handled=true;
        };
        var dataFields = Stack(Field(L("数值列名 · 逗号分隔，留空取前四个数值列", "Value headers · comma-separated, default first four"), fields),
            Hint(L("第一列为日期或标签，按输入顺序绘制。空白保留为缺失值。", "First column supplies ordered labels. Empty cells stay missing.")), input);
        var edit = Btn(L("编辑数据", "Edit data"), () => { dataFields.Visibility = Visibility.Visible; input.Focus(); });
        edit.Visibility = Visibility.Collapsed;
        void Invalidate() { if(!loading)modified=true;plotted=null;pointBar.Visibility=marker.Visibility=stats.Visibility=Visibility.Collapsed;bitmap = null; image.Source = null; dataFields.Visibility = Visibility.Visible; edit.Visibility = Visibility.Collapsed; }
        foreach (var box in new[] { title, unit, fields, input }) box.TextChanged += (_, _) => Invalidate();
        style.SelectionChanged += (_, _) => Invalidate();
        async Task Import(string path,ToolInput? transfer=null)
        {
            if(transfer==null && !MayReplace())return;
            await Run(async token =>
            {
                var text = await Task.Run(() => TextTable.FromFile(path, token).Delimited(), token);
                token.ThrowIfCancellationRequested();
                if (Alive)
                {
                    loading=true;
                    if(transfer?.Recipe!=null)fields.Text=string.Join(",",transfer.Recipe.GroupNames);
                    input.Text = text;
                    loading=false;
                    modified=false;
                    Say(Path.GetFileName(path));
                }
            });
        }
        void SetSample()
        {
            input.Text = L("月份\t计划\t实际\n一月\t18\t21\n二月\t24\t26\n三月\t29\t22\n四月\t25\t28\n五月\t30\t33\n六月\t36\t35",
                "Month\tPlan\tActual\nJan\t18\t21\nFeb\t24\t26\nMar\t29\t22\nApr\t25\t28\nMay\t30\t33\nJun\t36\t35");
            fields.Clear();
        }
        var draw = WorkBtn(L("绘制图表", "Draw"), async token =>
        {
            string raw = input.Text, keys = fields.Text;
            var table = await Task.Run(() => PlotTable.From(TextTable.Parse(raw, token), keys), token);
            token.ThrowIfCancellationRequested();
            bitmap = table.Draw(title.Text, style.SelectedIndex == 1, unit.Text);
            image.Source=bitmap;plotted=table;point.Maximum=Math.Max(0,table.Labels.Length-1);
            series.ItemsSource=table.Series.Select(s=>s.Name).ToArray();series.SelectedIndex=0;
            locked.IsChecked=false;stats.Text=table.Statistics();stats.Visibility=Visibility.Visible;
            point.Value=0;PointInfo(0);pointBar.Visibility=Visibility.Visible;
            edit.Visibility = Visibility.Visible; dataFields.Visibility = Visibility.Collapsed;
            _owner.Viewport.ScrollToHome();
            if(_owner.ActualHeight<640)RevealResult(chart);
            Say(L("已绘制，空白数值处断开。", "Rendered. Missing values leave gaps.") + " · " + table.Labels.Length + " × " + table.Series.Length);
        }, true, "DrawPlot");
        Add(Line(Field(L("图表标题", "Chart title"), title), Field(L("单位", "Units"), unit), Field(L("类型", "Style"), style)),
            dataFields,
            Row(edit, Btn(L("粘贴表格", "Paste cells"), ()=>{if(MayReplace())input.Text=ClipboardText();}),
                AsyncBtn(L("选文件", "Browse"), async () => { if (PickMany(TextTable.TableFilter, false).FirstOrDefault() is string file) await Import(file); }),
                Btn(L("填入示例", "Example"),()=>{if(MayReplace()){SetSample();modified=false;}}), draw,
                Btn(L("复制图片", "Copy image"), () => { if (bitmap != null) { AppClipboard.SetImage(bitmap); Say(Loc.Get("Kit.Copy")); } else Say(L("请先绘图", "Draw the chart first.")); }),
                Btn(L("保存 PNG", "Save PNG"), () =>
                {
                    if (bitmap == null) { Say(L("请先绘图", "Draw the chart first.")); return; }
                    if (SavePath(ToolFiles.NewName("plot", ".png"), "PNG|*.png") is not string file) return;
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); ToolFiles.Create(file, encoder.Save); modified=false;Exported(file);Say(file);
                })),pointBar,chart,stats);
        _activate = arg =>
        {
            if(arg==null)return;
            if(arg.Files is {Length:>1})throw new InvalidDataException(L("图表每次读取一份表格。","Choose one table for a chart."));
            if((arg.Recipe!=null || arg.Text!=null || arg.Files is {Length:>0}) && !MayReplace()){DeclineInput();return;}
            if (arg.Files?.FirstOrDefault() is string file){_ = Import(file,arg);return;}
            loading=true;
            if(arg.Recipe!=null){fields.Text=string.Join(",",arg.Recipe.GroupNames);input.Clear();modified=false;}
            if(arg.Source=="diff"){fields.Clear();title.Text=arg.Title??title.Text;}
            if(arg.Text!=null){input.Text=arg.Text;modified=false;}
            loading=false;
        };
    }
}
