using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildData(string id)
    {
        if (id == "Tables") Tables();
        if (id == "Actions") QuickActions();
        if (id == "Chart") Chart();
    }

    void BindDrop(FrameworkElement target, Action<string[], string?> accept)
    {
        target.AllowDrop = true;
        target.PreviewDragOver += (_, e) =>
        {
            if(e.Data.GetDataPresent("JeffBox.Step"))return;
            e.Handled = true;
            e.Effects = (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText))
                ? DragDropEffects.Copy & e.AllowedEffects : DragDropEffects.None;
        };
        target.PreviewDrop += (_, e) =>
        {
            if(e.Data.GetDataPresent("JeffBox.Step"))return;
            e.Handled = true;
            e.Effects = DragDropEffects.Copy & e.AllowedEffects;
            if (e.Effects == DragDropEffects.None) return;
            Safe(() =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) accept(files, null);
                else if (e.Data.GetData(DataFormats.UnicodeText) is string value) accept([], value);
            });
        };
    }

    sealed record TableBatch(string?[] Paths,string[] Text,bool[] Dirty,string Key)
    {
        internal bool Has(int index)=>Paths[index]!=null || Text[index].Length>0;
        internal bool Empty=>!Has(0)&&!Has(1);
        internal bool HandEdited=>Dirty.Any(v=>v);
    }
    void Tables()
    {
        var inputs = new TextBox[2]; var fileLabels = new TextBlock[2];
        var paths = new string?[2]; bool filling = false;
        var dirty=new bool[2];
        TableBatch? previous=null;
        _draft=()=>dirty.Any(v=>v)||previous?.HandEdited==true;
        var history= new WrapPanel{Visibility=Visibility.Collapsed};
        var key = Input(L("匹配列", "Key columns"), max: 255);
        string?[] states = ["diff", null, "changed", "new", "gone", "duplicate", "empty", "same"];
        var differences = Combo(L("按状态筛选","Filter status"),
            [L("只看变化", "Changes only"), L("全部记录","All rows"), L("修改","Changed"), L("新增","Added"),
             L("缺失","Missing"), L("重复键","Duplicate"), L("空键","Blank key"), L("未变","Unchanged")],136);
        var search = Input(L("搜索编号、字段或值","Find key, field or value"),max:200);
        var summary = Label("",12,true,"Accent",new Thickness(4,6,8,0));
        var searchBox = Line(SearchField(search),summary);
        var filters = Line(searchBox,differences);
        filters.Visibility=Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetAutomationId(search,"TableSearch");
        System.Windows.Automation.AutomationProperties.SetAutomationId(differences,"TableState");
        var result = List(L("对比结果", "Differences"), 172);
        result.ItemTemplate = (DataTemplate)_owner.FindResource("CompareLine");
        var columns = new Grid { Margin = new Thickness(12, 2, 19, 5) };
        string[] headings = [L("状态", "State"), L("编号", "Key"), L("字段", "Fields"), L("旧值", "Before"), L("新值", "After")];
        double[] widths = [1.08, 1, 1.1, 1.35, 1.35];
        for (int i = 0; i < headings.Length; i++)
        {
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i], GridUnitType.Star) });
            var heading = Label(headings[i], 12, true, "TextSub");
            Grid.SetColumn(heading, i); columns.Children.Add(heading);
        }
        var totals = Hint(L("匹配列可用逗号分隔，留空时使用原表第一列。", "Use comma-separated keys or leave blank for the first column."));
        var details = new FieldComparison();
        var fieldFilter=Combo(L("筛选修改字段","Filter by changed field"),[L("全部字段","All fields")],157);
        fieldFilter.Visibility=Visibility.Collapsed;
        List<TableChange> data = [];
        CancellationTokenSource? pending = null;
        _dispose.Add(()=>pending?.Cancel());
        bool rebuilding = false;
        void Invalidate()
        {
            pending?.Cancel();
            Review=null;
            data = []; result.ItemsSource = null; details.Display(null,null);fieldFilter.Visibility=Visibility.Collapsed;
            filters.Visibility=Visibility.Collapsed;
            rebuilding=true;
            fieldFilter.ItemsSource=null;
            search.Clear();
            differences.SelectedIndex=0;
            rebuilding=false;
            totals.Text = L("等待对比 · 编号按文本处理", "Ready to compare · IDs are text");
        }
        TableBatch Snapshot()=>new(paths.ToArray(),inputs.Select(t=>t.Text).ToArray(),dirty.ToArray(),key.Text);
        void Remember()
        {
            var before=Snapshot();
            if(!before.Empty){previous=before;history.Visibility=Visibility.Visible;}
        }
        void Load(int i, string? path, string? text = null,bool edited=false)
        {
            if(text?.Length>TextTable.MaxChars)throw new InvalidDataException(Loc.Get("Box.Large"));
            dirty[i]=edited && path==null && !string.IsNullOrEmpty(text);
            filling = true;
            paths[i] = path;
            var labels=ToolFiles.SourceNames(paths);
            for(int n=0;n<2;n++)
                fileLabels[n].Text=paths[n]==null ? L("可直接粘贴带表头的单元格", "Paste cells including headers") : labels[n];
            fileLabels[i].ToolTip = path; System.Windows.Automation.AutomationProperties.SetHelpText(fileLabels[i],path??"");
            inputs[i].Text = text ?? "";
            inputs[i].Visibility = Vis(path == null);
            filling = false;
            Invalidate();
        }
        bool MayReplace()=>previous?.HandEdited!=true || Confirm(L("上次保留的手工输入将被新的撤销记录替换，继续吗？","Replace the previous unsaved undo snapshot?"));
        void ReplaceSide(int index,string? file,string? text=null)
        {
            if(paths[index]!=null || inputs[index].Text.Length!=0)
            {
                if(!MayReplace())return;
                Remember();
            }
            Load(index,file,text,true);
        }
        bool NewBatch(string? left,string? right,string? text=null,bool manual=false)
        {
            if(text?.Length>TextTable.MaxChars)throw new InvalidDataException(Loc.Get("Box.Large"));
            if(!MayReplace()){DeclineInput();return false;}
            Remember();Load(0,left,text,manual);Load(1,right);
            key.Clear();
            if(previous!=null)Say(L("已分开新旧批次。可恢复上一批或明确选择替换哪一侧。","New batch. Restore the old one or choose which side to replace."));
            return true;
        }
        void Restore(int replace)
        {
            if(previous==null)return;
            var old=previous;
            var now=Snapshot();
            if(replace>=0 && (now.Empty || now.Has(1)))throw new InvalidDataException(L("仅收到一份新表时可替换指定侧。","Supply a single new table to choose a side."));
            previous=replace<0?now:old;
            for(int i=0;i<2;i++)
            {
                var src=i==replace?now:old;
                int from=i==replace?0:i;
                Load(i,src.Paths[from],src.Text[from],src.Dirty[from]);
            }
            key.Text=old.Key;
            history.Visibility=Vis(!now.Empty);
            Say(L("已载入，请核对来源再比较。","Review both sources before comparing."));
        }
        history.Children.Add(Btn(L("恢复上一批" ,"Previous batch"),()=>Restore(-1),id:"RestoreTables"));
        history.Children.Add(Btn(L("替换上次原表","Replace previous left"),()=>Restore(0)));
        history.Children.Add(Btn(L("替换上次新表","Replace previous right"),()=>Restore(1)));
        Grid pair = new();
        pair.ColumnDefinitions.Add(new()); pair.ColumnDefinitions.Add(new());
        for (int j = 0; j < 2; j++)
        {
            int i = j;
            string title = i == 0 ? L("原表", "Previous") : L("新表", "Current");
            inputs[i] = Input(title, lines: 3, max: TextTable.MaxChars);
            fileLabels[i] = Hint(L("粘贴带表头的单元格，或选择文件", "Paste cells with headers or select a file"));
            fileLabels[i].TextWrapping=TextWrapping.NoWrap; fileLabels[i].TextTrimming=TextTrimming.CharacterEllipsis;
            inputs[i].TextChanged += (_, _) => { if (!filling){dirty[i]=inputs[i].Text.Length>0;Invalidate();} };
            var source = Stack(Heading(title), fileLabels[i],
                Row(Btn(L("选文件", "Browse"), () => { if (PickMany(TextTable.TableFilter, false).FirstOrDefault() is string path) ReplaceSide(i,path); }),
                    Btn(L("粘贴", "Paste"), () => ReplaceSide(i,null,ClipboardText())), Btn(L("清空", "Clear"), () => ReplaceSide(i,null))),
                inputs[i]);
            var sheet = Sheet(source); Grid.SetColumn(sheet, i); pair.Children.Add(sheet);
            foreach (var command in ToolLabels.Controls(sheet).OfType<Button>())
                System.Windows.Automation.AutomationProperties.SetHelpText(command, title);
            BindDrop(sheet, (files, text) => { if(files.Length==2)NewBatch(files[0],files[1]); else if(files.Length>2)throw new InvalidDataException(L("请选择两份表。","Select two tables."));else ReplaceSide(i,files.FirstOrDefault(),text); });
        }
        void CommitRows(TableChange[] rows,TableChange? prior)
        {
            result.ItemsSource=rows;
            summary.Text=$"{rows.Length:N0} / {data.Count:N0}";
            if (rows.Length>0)
            {
                result.SelectedIndex = prior == null ? 0 : Math.Max(0,Array.FindIndex(rows,r=>ReferenceEquals(r,prior)));
                result.ScrollIntoView(result.SelectedItem);
            }
            else
            {
                details.Display(null,null);
                if (data.Count>0) Say(L("没有匹配记录。可修改筛选条件或选择全部记录。","No matching rows. Change the filters or choose All rows."));
            }
        }
        async void Display(bool delayed=false)
        {
            if(rebuilding || differences.SelectedIndex<0)return;
            pending?.Cancel();
            var prior = result.SelectedItem as TableChange;
            var rows = data;
            string? field=fieldFilter.SelectedIndex>0?fieldFilter.SelectedItem as string:null;
            var terms=search.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            var state=states[differences.SelectedIndex];
            TableChange[] Apply(CancellationToken token)
            {
                if(terms.Length==0 && state==null && field==null)return rows.ToArray();
                var matches=new List<TableChange>(Math.Min(rows.Count,4096));
                foreach(var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    if(row.Includes(terms, field, state))matches.Add(row);
                }
                return matches.ToArray();
            }
            if(rows.Count < 3000){CommitRows(Apply(default),prior);return;}
            using var cts=pending=new CancellationTokenSource();
            result.ItemsSource=null;
            summary.Text=L("筛选中…","Filtering…");
            try
            {
                if(delayed)await Task.Delay(130,cts.Token);
                var found=await Task.Run(()=>Apply(cts.Token),cts.Token);
                if(Alive && !cts.IsCancellationRequested && pending==cts)CommitRows(found,prior);
            }
            catch(OperationCanceledException) when(cts.IsCancellationRequested) { }
            catch(Exception ex) { if(Alive && pending==cts)_owner.Error(ex); }
            finally { if(pending==cts)pending=null; }
        }
        differences.SelectionChanged += (_, _) => Display();
        search.TextChanged += (_, _) => Display(true);
        search.PreviewKeyDown += (_,e)=>{
            if(e.Key==Key.Enter && result.SelectedItem!=null){e.Handled=true;result.Focus();result.ScrollIntoView(result.SelectedItem);}
        };
        fieldFilter.SelectionChanged+=(_,_)=>Display();
        result.SelectionChanged += (_, _) => details.Display(result.SelectedItem as TableChange,
            fieldFilter.SelectedIndex > 0 ? fieldFilter.SelectedItem as string : null);
        key.TextChanged += (_, _) => { if (!filling) Invalidate(); };
        var compare = WorkBtn(L("比较两表", "Compare"), async token =>
        {
            Invalidate();
            var payload = inputs.Select(b => b.Text).ToArray();
            var files = paths.ToArray(); string fields = key.Text.Trim();
            var report = await Task.Run(() =>
            {
                TextTable Read(int i) => files[i] is string path ? TextTable.FromFile(path, token) : TextTable.Parse(payload[i], token);
                var first = Read(0); var second = Read(1);
                string actual = fields.Length == 0 ? first.Headers[0] : fields;
                var changes=first.Compare(second, actual, token);
                var counts=new Dictionary<string,int>(StringComparer.Ordinal);
                var names=new HashSet<string>(StringComparer.Ordinal);
                var review=new List<TableChange>(8);
                foreach(var row in changes)
                {
                    token.ThrowIfCancellationRequested();
                    counts[row.State]=counts.GetValueOrDefault(row.State)+1;
                    if(row.State!="same" && review.Count<8)review.Add(row);
                    foreach(var cell in row.Cells)names.Add(cell.Field);
                }
                return (actual, changes, counts, review, fields:names.ToArray());
            }, token);
            token.ThrowIfCancellationRequested();
            data = report.changes;
            int CountOf(string kind) => report.counts.GetValueOrDefault(kind);
            int actualChanges=data.Count-CountOf("same");
            Review=actualChanges==0?null:new PendingReview(
                L($"两表核对 · {actualChanges} 项变化",$"Table review · {actualChanges} changes"),
                string.Join(Environment.NewLine,fileLabels.Select(l=>l.Text)),report.review.ToArray());
            var changedFields=report.fields;
            rebuilding=true;
            fieldFilter.ItemsSource=changedFields.Prepend(L("全部字段","All fields")).ToList();
            fieldFilter.SelectedIndex=0;fieldFilter.Visibility=Vis(changedFields.Length>0);
            filters.Visibility=Visibility.Visible;
            search.Clear();
            differences.SelectedIndex=0;
            rebuilding=false;
            filling = true; key.Text = report.actual; filling = false;
            totals.Text = L($"新增 {CountOf("new")}    缺失 {CountOf("gone")}    修改 {CountOf("changed")}    重复 {CountOf("duplicate")}    空键 {CountOf("empty")}    未变 {CountOf("same")}",
                $"Added {CountOf("new")}    Missing {CountOf("gone")}    Changed {CountOf("changed")}    Duplicate {CountOf("duplicate")}    Blank {CountOf("empty")}    Same {CountOf("same")}");
            Display(); Say(L("按记录号定位，表头为第 1 条。原文件保持不变。", "Record numbers include headers. Source files are unchanged."));
        }, true, "CompareTables");
        IEnumerable<TableChange> VisibleRows()
        {
            if (result.Items.Count == 0) throw new InvalidDataException(L("没有可导出的结果", "No results to export"));
            return result.Items.Cast<TableChange>();
        }
        void MakeComparisonPlot()
        {
            var visible=VisibleRows();
            var selected=fieldFilter.SelectedIndex>0?fieldFilter.SelectedItem as string:
                visible.SelectMany(c=>c.Cells).FirstOrDefault(c=>c.Delta!=null)?.Field;
            if(selected==null)throw new InvalidDataException(L("请先比较存在数值差异的表格。","Compare tables with numeric changes first."));
            var values=new List<string[]>();
            foreach(var change in visible)
            {
                if(change.Cells.FirstOrDefault(c=>c.Field==selected) is not {Delta:not null} value)continue;
                values.Add([change.Key,value.Before!,value.After!]);
                if (values.Count>600) throw new InvalidDataException(L("图表最多 600 个数据点。请先筛选要比较的编号。","Charts allow 600 points. Filter the keys first."));
            }
            if(values.Count==0)throw new InvalidDataException(L("所选列没有数值修改。","No numeric changes in the selected field."));
            var changed=new TextTable([L("编号","ID"),L("原值","Before"),L("新值","After")],values);
            Go("Chart",new ToolInput(Text:changed.Delimited(),Title:selected,Source:"diff"));
        }
        Add(history,pair, Field(L("匹配列 · 多列用逗号分隔，留空默认第一列", "Match columns · comma-separated, default first column"),
                Line(key, compare)), Row(fieldFilter,Btn(L("交换两侧","Swap"),()=>{
                    var snap=Snapshot();
                    Load(0,snap.Paths[1],snap.Text[1],snap.Dirty[1]);
                    Load(1,snap.Paths[0],snap.Text[0],snap.Dirty[0]);
                }), Btn(L("复制结果", "Copy rows"), () => Copy(TextTable.Changes(VisibleRows()).Delimited(safe: true))),
                Btn(L("导出 CSV", "Export CSV"), () =>
                {
                    var table = TextTable.Changes(VisibleRows());
                    if (SavePath(ToolFiles.NewName("diff", ".csv"), "CSV|*.csv") is not string dest) return;
                    ToolFiles.Write(dest, table.Delimited(',', true), true); Exported(dest);Say(dest);
                }), Btn(L("选中项转待办", "Review task"), () =>
                {
                    if (result.SelectedItem is not TableChange c || c.State == "same") return;
                    var title = L("核对表格 · ", "Review row · ") + c.Key;
                    if (Confirm(title + Environment.NewLine + c)) Say(_host.SaveCapturedTask(title + Environment.NewLine + c, EntryChoice.Literal)
                        ? Loc.Get("Actions.Saved") : Loc.Get("Actions.Failed"));
                }),Btn(L("变化图","Plot changes"),MakeComparisonPlot)), totals, filters, columns, result, details,
            Hint(L("支持 CSV、TSV 和 XLSX 首个可见工作表。读取已保存的公式结果和数值原值，复杂格式和日期建议从 Excel 复制。",
                "CSV, TSV or first visible XLSX sheet. Numeric values and saved formula results only. Paste formatted dates from Excel.")));
        _activate = arg => {
            if(arg?.Files is {Length:>0} f){
                if(f.Length>2)throw new InvalidDataException(L("请选择两份表。","Select two tables."));
                if(!NewBatch(f[0],f.Length==2?f[1]:null))return;
            }
            else if(arg?.Text!=null)
            {
                if(!NewBatch(null,null,arg.Text,arg.Source=="handoff"))return;
            }
            else if(arg?.Recipe!=null && !NewBatch(null,null))return;
            if(arg?.Recipe!=null)key.Text=arg.Recipe.KeyFields;
        };
    }

    sealed record ActionInput(string Text, string[] Files, BitmapSource? Picture, bool Edited)
    {
        public bool Empty => Text.Length == 0 && Files.Length == 0 && Picture == null;
    }

    void QuickActions()
    {
        string[] files = [];
        BitmapSource? picture = null;
        ActionInput? prior = null;
        bool filling = false, edited = false;
        var thumb = new Image { MaxHeight = 142, Stretch = System.Windows.Media.Stretch.Uniform, Margin = Gap, Visibility = Visibility.Collapsed };
        var source = Input(L("输入", "Input"), lines: 5, max: 1_000_000);
        var result = Input(L("转换结果", "Converted text"), lines: 6, readOnly: true);
        var actions = new WrapPanel();
        var match = Hint("");
        var summary = Label("",12,true,"Accent",Gap);
        var refresh = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        var undo = Btn(Loc.Get("Actions.Undo"), () => { }, id:"UndoActionBatch");
        undo.Click += (_, _) => Safe(Restore);
        _draft = () => (edited && !string.IsNullOrWhiteSpace(source.Text)) || prior?.Edited == true;
        _dispose.Add(refresh.Stop);
        _leave = refresh.Stop;
        void Refresh()
        {
            refresh.Stop();
            string raw = source.Text;
            result.Clear();
            actions.Children.Clear();
            actions.IsEnabled = true;
            undo.IsEnabled = prior != null;
            source.Visibility = Vis(picture == null);
            thumb.Source = picture;
            thumb.Visibility = Vis(picture != null);
            void Offer(string text, Action fn, bool primary = false) => actions.Children.Add(Btn(text, fn, primary));
            void Route(string id, string label, ToolInput input, bool primary = false)
            {
                if (!_host.ToolSettings.Toolbox.Disabled.Contains(id))
                    Offer(label, () => Go(id, input), primary);
            }
            if (picture != null)
            {
                match.Text = L("剪贴板图片", "Clipboard image") + $" · {picture.PixelWidth} × {picture.PixelHeight}";
                var pic = new ToolInput(Picture: picture);
                Route("Images",L("实色遮挡与压缩", "Redact or resize"),pic,true);
                Route("Pin",L("贴图或 OCR", "Pin or OCR"),pic);
                Route("Guide",L("图文步骤", "Guide"),pic);
                return;
            }
            if (files.Length > 0)
            {
                match.Text = L($"已选 {files.Length} 项", $"{files.Length} items");
                var arg = new ToolInput(Files: files);
                if (files.Any(Directory.Exists))
                {
                    if (files.Length <= 2 && files.All(Directory.Exists))
                        Route("Deliver",L("目录检查","Delivery"),arg,true);
                    if (files.Length == 1)
                    {
                        Route("Growth",L("空间变化","Disk changes"),arg);
                        Route("Paths",L("快跳","Folders"),arg);
                        Route("Scene",L("保存为现场","Save scene"),arg);
                    }
                    else if (files.Length > 2 || files.Any(p=>!Directory.Exists(p)))
                        match.Text += L(" · 请将文件与目录分开处理", " · Separate files and folders");
                }
                else
                {
                    bool first = true;
                    foreach (var route in ToolRoute.ForFiles(files).Where(t=>t.Id!="Actions" && !_host.ToolSettings.Toolbox.Disabled.Contains(t.Id)))
                    {
                        Route(route.Id,ToolCatalog.Find(route.Id)!.Name,route.Input,first);
                        first = false;
                    }
                    if (files.Length == 1 && Path.GetExtension(files[0]).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp")
                        Route("Home", L("物品照片", "Item photo"),arg);
                    if (files.Length <= 40)
                        Offer(Loc.Get("Quick.Inbox"), () => ToInbox(files));
                }
                Offer(L("复制路径", "Copy paths"), () => Copy(string.Join(Environment.NewLine, files)));
                return;
            }
            int lines = raw.Length == 0 ? 0 : 1 + raw.AsSpan().Count('\n');
            match.Text = raw.Length == 0 ? L("文字、链接、表格、图片或文件", "Text, links, tables, images or files") :
                L($"{raw.Length:N0} 个字符 · {lines:N0} 行", $"{raw.Length:N0} characters · {lines:N0} lines");
            if (string.IsNullOrWhiteSpace(raw)) return;
            void Transform(string label, Func<string> fn, bool primary = false)
            {
                actions.Children.Add(WorkBtn(label, async token =>
                {
                    string value;
                    try { value = await Task.Run(fn, token); }
                    catch (JsonException ex)
                    {
                        throw new InvalidDataException(L($"JSON 格式错误 · 第 {ex.LineNumber+1} 行 · 字节位置 {ex.BytePositionInLine+1}",
                            $"Invalid JSON · line {ex.LineNumber+1}, byte {ex.BytePositionInLine+1}"),ex);
                    }
                    token.ThrowIfCancellationRequested();
                    if (!Alive || source.Text != raw || files.Length > 0 || picture != null) return;
                    if (value.Length > source.MaxLength) throw new InvalidDataException(Loc.Get("Box.Large"));
                    result.Text = value;
                    summary.Text = label + $"    {raw.Length:N0} → {value.Length:N0}    " +
                        L($"{(value.Length==0?0:value.AsSpan().Count('\n')+1):N0} 行", $"{(value.Length==0?0:value.AsSpan().Count('\n')+1):N0} lines");
                    Say(value == raw ? L("内容没有变化。","Content is unchanged.") : summary.Text);
                    if(value.Length>0)result.BringIntoView();
                },primary));
            }
            var input = new ToolInput(Text: raw);
            if (InboxClip.IsWeb(raw.Trim()))
            {
                Route("Clip",L("网页摘录", "Clip page"),input,true);
                Transform(L("移除追踪参数", "Clean URL"),() => CleanAddress(raw.Trim()));
            }
            if (raw.Contains('\t') || raw.Contains(',') && raw.Contains('\n'))
            {
                Route("Chart",L("图表", "Chart"),input,true);
                Transform(L("转 Markdown 表格", "Markdown table"),() => TextTable.Parse(raw).Markdown());
                Route("Tables",L("表格对比", "Compare"),input with {Source="handoff"});
            }
            if (raw.AsSpan().TrimStart() is [ '{' or '[', .. ])
            {
                string Json(bool pretty)
                {
                    using var doc = JsonDocument.Parse(raw);
                    return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = pretty });
                }
                Transform(L("格式化 JSON", "Format JSON"), () => Json(true),true);
                Transform(L("紧凑 JSON", "Compact JSON"), () => Json(false));
            }
            string[] Lines() => raw.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Transform(L("按行去重", "Unique lines"), () => string.Join(Environment.NewLine, Lines().Distinct()));
            Transform(L("重复次数", "Count repeats"), () => string.Join(Environment.NewLine, Lines().GroupBy(s=>s)
                .OrderByDescending(g=>g.Count()).Select(g=>g.Count()+"\t"+g.Key)));
            Transform(L("排序", "Sort"), () => string.Join(Environment.NewLine, Lines().Order(StringComparer.CurrentCulture)));
            Transform(L("合并换行", "Join lines"), () => string.Join(" ", Lines()));
            Transform(L("删除空行", "Remove blank lines"), () => string.Join(Environment.NewLine,
                raw.ReplaceLineEndings("\n").Split('\n').Where(s=>!string.IsNullOrWhiteSpace(s))));
            Route("Pin",L("贴在屏幕上", "Pin text"),input);
            Route("Cards",L("制成复习卡", "Make card"),input);
            Route("Share",L("发送到手机", "Send to phone"),input);
        }
        ActionInput Current() => new(files.Length == 0 ? source.Text : "",files,picture,edited && source.Text.Length>0);
        void Set(ActionInput state)
        {
            filling = true;
            try
            {
                files = state.Files;
                picture = state.Picture;
                source.IsReadOnly = files.Length > 0;
                source.Text = files.Length > 0 ? string.Join(Environment.NewLine, files) : state.Text;
                edited = state.Edited;
            }
            finally { filling = false; }
            Refresh();
        }
        void Restore()
        {
            if (prior == null) return;
            var old = prior;
            prior = Current();
            Set(old);
        }
        void Transfer(string[] paths, string? text, BitmapSource? image, bool manual)
        {
            if (text?.Length > source.MaxLength || paths.Length > 2000) throw new InvalidDataException(Loc.Get("Box.Large"));
            var next = new ActionInput(paths.Length == 0 ? text ?? "" : "", paths.Select(ToolFiles.LocalPath).ToArray(),
                image == null ? null : ToolRaster.Detach(image), manual && paths.Length == 0 && !string.IsNullOrEmpty(text));
            var current = Current();
            if (current.Empty && next.Empty) return;
            if (prior?.Edited == true && !current.Empty &&
                !Confirm(L("新的撤销记录会替换上一批手工输入。继续？","Replace the earlier manual input in undo history?")))
            { DeclineInput(); return; }
            if (!current.Empty) prior = current;
            Set(next);
        }
        void Accept(string[] paths,string? text) => Transfer(paths,text,null,true);
        void Paste()
        {
            if (AppClipboard.ContainsFileDropList()) Accept(AppClipboard.GetFileDropList().Cast<string>().ToArray(), null);
            else if (AppClipboard.ContainsImage() && AppClipboard.GetImage() is { } clip) Transfer([],null,clip,true);
            else Accept([], ClipboardText());
        }
        refresh.Tick += (_, _) => { refresh.Stop(); if(Alive && _owner.ActivePage == this) Safe(Refresh); };
        source.TextChanged += (_, _) =>
        {
            if (filling) return;
            edited = source.Text.Length > 0;
            result.Clear();
            actions.IsEnabled = false;
            refresh.Stop();
            refresh.Start();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (source.IsKeyboardFocused && !source.IsReadOnly && !AppClipboard.ContainsFileDropList() && !AppClipboard.ContainsImage()) return;
            e.Handled = true; Safe(Paste);
        };
        var zone = Sheet(Stack(Heading(L("拖入资料或手动粘贴", "Drop or paste content")), match, source, thumb,
            Row(Btn(L("粘贴", "Paste"), Paste, true), Btn(L("选文件", "Browse"), () => { var chosen = PickMany(); if (chosen.Length != 0) Accept(chosen, null); }),
                Btn(L("清空", "Clear"), () => Accept([], null)),undo)));
        BindDrop(this, Accept);
        var outcome=Stack(summary, result, Row(Btn(L("复制结果", "Copy"), () => Copy(result.Text), true),
            Btn(L("结果继续处理", "Use result"), () => Accept([], Required(result.Text, L("处理结果", "Result")))),
            Btn(L("存入收件箱", "Save to inbox"), () => CopyToInbox(InboxClip.Paste(result.Text))),
            Btn(L("保存为速记","Save quick note"),()=>SaveNote(result.Text))));
        Add(zone,actions,outcome);
        outcome.Visibility=Visibility.Collapsed;
        result.TextChanged+=(_,_)=>outcome.Visibility=Vis(result.Text.Length>0);
        _activate = data => {
            if(data != null && (data.Text != null || data.Picture != null || data.Files is {Length:>0}))
            {
                if(edited && prior?.Edited != true && !Confirm(L("载入新批次，保留一步撤销？","Load new content with one undo step?"))){DeclineInput();return;}
                Transfer(data.Files??[],data.Text,data.Picture,false);
            }
            else if(actions.Children.Count==0 || !actions.IsEnabled)Refresh();
        };
    }

    internal static string CleanAddress(string raw)
    {
        var uri = new Uri(raw);
        var args = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var keep = args.Where(p =>
        {
            var key = Uri.UnescapeDataString(p.Split('=')[0]).ToLowerInvariant();
            return !(key.StartsWith("utm_", StringComparison.Ordinal) || key is "gclid" or "fbclid" or "spm" or "msclkid");
        }).ToList();
        return uri.GetLeftPart(UriPartial.Path) + (keep.Count == 0 ? "" : "?" + string.Join("&", keep)) + uri.Fragment;
    }
}
