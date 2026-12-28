using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildFiles(string id)
    {
        if (id == "Deliver") Delivery();
        if (id == "Organize") OrganizeFiles();
        if (id == "Growth") DiskChanges();
        if (id == "Paths") Locations();
    }

    UIElement FolderField(string title, TextBox path)
    {
        BindDrop(path, (files, text) => path.Text = files.FirstOrDefault() ?? text ?? "");
        return Field(title, Line(PathPresenter.Wrap(path), Btn(L("浏览", "Browse"), () => { if (Folder() is string chosen) path.Text = chosen; })));
    }

    void Delivery()
    {
        DeliveryPlan? plan = null;
        HashSet<string>? requested=null;
        var prior = Input(L("上次目录", "Previous folder"));
        var current = Input(L("本次目录", "Current folder"));
        var required = Input(L("必需的相对路径", "Required paths"), lines: 2);
        var exclude=Input(L("额外排除","Exclude"),max:1200);
        var preset = Combo(L("检查模板", "Presets"), [L("自定义", "Custom"), L("软件交付", "Software"), L("报销资料", "Expenses"), L("项目交接", "Handoff")], 132);
        var list = List(L("交付清单", "Contents"), 180);
        list.ItemTemplate = (DataTemplate)_owner.FindResource("DeliveryLine");
        var selected = Hint("");
        var info = Hint(L("填写必需文件的相对路径，每行一项或用分号分隔。", "Enter required relative paths separated by lines or semicolons."));
        var changes = Check(L("仅看变化", "Changes only"));
        var picked = Check(L("仅看已选", "Checked only"));
        Button? verifyButton=null,exportButton=null;
        var search = Input(L("查清单 · 文件名、目录或 *.pdf", "Filter list · path or *.pdf"),max:180);
        var amount = Label("",12,true,"Accent",new Thickness(3,5,5,2));
        var filterBar = Line(SearchField(search),amount);
        filterBar.Visibility=Visibility.Collapsed;
        var matcher = new FileMatcher("");
        bool Matches(DeliveryRow row) => (changes.IsChecked!=true || !row.Unchanged) &&
            (picked.IsChecked!=true || row.Included && row.CanInclude) && matcher.Matches(row.Name);
        var detail = Hint("");
        detail.Visibility = Visibility.Collapsed;
        void Reset()
        {
            plan = null; list.ItemsSource = null; detail.Text = selected.Text = info.Text = "";
            detail.Visibility = filterBar.Visibility = Visibility.Collapsed;
            selected.ToolTip = null;
            _owner.UpdatePrimary(verifyButton,exportButton,false);
        }
        void Update()
        {
            if (plan == null) return;
            var included = plan.Rows.Where(r => r.CanInclude && r.Included).ToArray();
            var missing = plan.Missing(required.Text);
            selected.Text = L($"已选 {included.Length} 项 · {ToolFiles.Size(included.Sum(r => r.Current!.Bytes))} · 跳过 {plan.Skipped.Count} · 排除 {plan.Rows.Count(r => r.Blocked)}",
                $"Selected {included.Length} · {ToolFiles.Size(included.Sum(r => r.Current!.Bytes))} · Skipped {plan.Skipped.Count} · Excluded {plan.Rows.Count(r => r.Blocked)}");
            int hidden = included.Count(r => !Matches(r));
            if (hidden != 0) selected.Text += L($" · 筛选外已选 {hidden} 项", $" · {hidden} checked outside filter");
            if (requested is { Count: > 0 })
            {
                var valid = plan.Rows.Where(r=>r.CanInclude).Select(r=>r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missingSources = requested.Where(s=>!valid.Contains(s)).ToArray();
                if (missingSources.Length > 0)
                    selected.Text += L($" · {missingSources.Length} 项传入文件缺失或被排除",$" · {missingSources.Length} incoming files missing or excluded");
            }
            amount.Text=$"{list.Items.Count:N0} / {plan.Rows.Count:N0}";
            _owner.UpdatePrimary(verifyButton,exportButton,plan.Verified && included.Length>0 && missing.Length==0);
            selected.ToolTip = string.Join(Environment.NewLine, plan.Skipped.Take(30));
            info.Text = missing.Length == 0 ? plan.Verified ? L("内容已复核 · 可勾选交付项", "Content verified · Select items for export") :
                L("快速预览只检查大小和时间。导出前需完整复核。", "Quick check uses timestamps and sizes. Verify before exporting.") :
                L("缺少必需项 · ", "Required files missing · ") + string.Join(" / ", missing.Take(6));
        }
        void Display()
        {
            if (plan == null) return;
            var priorRow = list.SelectedItem as DeliveryRow;
            filterBar.Visibility=Visibility.Visible;
            var visible=plan.Rows.Where(Matches).ToList();
            list.ItemsSource=visible;
            if (priorRow!=null && visible.Contains(priorRow))list.SelectedItem=priorRow;
            Update();
        }
        search.TextChanged+=(_,_)=>{matcher=new FileMatcher(search.Text);Display();};
        void InspectSelected()
        {
            if(plan==null || list.SelectedItem is not DeliveryRow {CanInclude:true} row)throw new InvalidDataException(L("选择一个可交付文件。","Select an available file."));
            var target=ToolFiles.LocalPath(Path.Combine(plan.CurrentRoot,row.Name));
            if(!LocalFiles.Under(plan.CurrentRoot,target))throw new InvalidDataException(Loc.Get("Box.Local"));
            Go("Peek",new ToolInput(Files:[target]));
        }
        list.PreviewKeyDown+=(_,e)=>{
            if (e.Key==System.Windows.Input.Key.Space && System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control)
            {e.Handled=true;Safe(InspectSelected);}
        };
        async Task Analyze(bool full, CancellationToken token)
        {
            string left = prior.Text.Trim(), right = current.Text.Trim();
            string masks=exclude.Text;
            var previous = plan?.Rows.Where(r => r.CanInclude && r.Included).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)??requested;
            Reset();
            var next = await Task.Run(() => DeliveryPlan.Inspect(right, left, full, token,masks), token);
            token.ThrowIfCancellationRequested();
            if (previous != null)
                foreach (var row in next.Rows) row.Included = row.CanInclude && previous.Contains(row.Name);
            plan = next;
            Display(); Say(selected.Text);
        }
        changes.Click += (_, _) => Display();
        picked.Click += (_, _) => Display();
        exclude.TextChanged+=(_,_)=>Reset();
        prior.TextChanged += (_, _) => Reset();
        current.TextChanged += (_, _) => {requested=null;Reset();};
        required.TextChanged += (_, _) => Update();
        preset.SelectionChanged += (_, _) => required.Text = preset.SelectedIndex switch
        {
            1 => "README.md; SHA256SUMS.txt; CHANGELOG.md",
            2 => L("发票.pdf; 行程单.pdf", "invoice.pdf; itinerary.pdf"),
            3 => L("交接说明.pdf; 清单.xlsx", "handoff.pdf; checklist.xlsx"),
            _ => ""
        };
        list.AddHandler(CheckBox.ClickEvent, new RoutedEventHandler((_, _) => { if (picked.IsChecked == true) Display(); else Update(); }));
        list.SelectionChanged += (_, _) =>
        {
            detail.Text = list.SelectedItem is DeliveryRow row ? row.Caption + (row.Prior != null ? " ← " + row.Prior : "") : "";
            detail.Visibility = Vis(detail.Text.Length != 0);
        };
        exportButton = WorkBtn(L("导出 ZIP", "Export ZIP"), async token =>
        {
            if (plan is not { Verified: true } ready) throw new InvalidDataException(L("请先完整复核。", "Verify the files first."));
            string mandatory = required.Text;
            var rows = ready.Rows.Where(x => x.Included && x.CanInclude).ToArray();
            if (rows.Length == 0 || ready.Missing(mandatory).Length > 0) throw new InvalidDataException(L("请选择文件并补齐必需项。", "Check selections and missing requirements."));
            if (rows.Any(r => !Matches(r)))
            {
                changes.IsChecked = false; picked.IsChecked = true; search.Clear(); Display();
                Say(L("有已勾选的文件被筛选隐藏，现已展开完整打包清单。核对后再导出。", "Some checked files were hidden. Review the full selection, then export again."), true);
                return;
            }
            var origins = L("本次交付","Current folder")+"  "+current.Text+Environment.NewLine+
                (string.IsNullOrWhiteSpace(prior.Text)?"":L("对照目录","Previous folder")+"  "+prior.Text+Environment.NewLine);
            if (!Confirm(origins+selected.Text + Environment.NewLine + L("仅写入勾选的文件。排除规则不能识别所有私人信息，请核对清单。",
                "Only checked files will be included. Review the list for sensitive information.") +
                Environment.NewLine + string.Join(Environment.NewLine, rows.Take(12).Select(r => r.Name)) + (rows.Length > 12 ? "\n…" : ""))) { Say(Loc.Get("Cancel")); return; }
            var path = SavePath(ToolFiles.NewName("delivery", ".zip"), "ZIP|*.zip");
            if (path == null) { Say(Loc.Get("Cancel")); return; }
            await Task.Run(() => ready.Export(path, mandatory, token), token);
            Exported(path);
            Say(path);
        }, true, "ExportDelivery");
        verifyButton=WorkBtn(L("完整复核", "Verify content"), t => Analyze(true, t), true, "CheckDelivery");
        _owner.UpdatePrimary(verifyButton,exportButton,false);
        Add(FolderField(L("本次交付目录", "Current folder"), current), FolderField(L("对照目录 · 可选", "Previous folder · optional"), prior),
            Line(Field(L("必需项 · 一行一个文件名或用分号分隔", "Required names · one per line or semicolon separated"), required),
                Field(L("检查模板", "Preset"), preset)),
            Field(L("额外排除文件名 · *.bak;*.psd","Extra exclusions · *.bak;*.psd"),exclude),
            Row(WorkBtn(L("快速预览", "Quick check"), t => Analyze(false, t)),verifyButton,
                exportButton, changes, picked, Btn(L("勾选 / 取消当前结果", "Toggle visible"), () =>
                {
                    var visible = list.Items.OfType<DeliveryRow>().Where(r => r.CanInclude).ToArray();
                    bool enabled = visible.Any(r => !r.Included);
                    foreach (var row in visible) row.Included = enabled;
                    Display();
                })),
            info,filterBar,list,detail,selected,Row(Btn(L("快看选中项","Preview selected"),InspectSelected),
            Btn(L("只保留可见项","Keep visible only"),()=>
            {
                if(plan==null)return;
                var visible=list.Items.OfType<DeliveryRow>().Where(r=>r.CanInclude).ToHashSet();
                if(visible.Count==0)throw new InvalidDataException(Loc.Get("Box.Empty"));
                if(!Confirm(L($"只勾选当前筛选内的 {visible.Count} 个可交付文件？其余勾选将取消。",
                    $"Check only the {visible.Count} available files shown and clear other selections?")))return;
                foreach(var row in plan.Rows)row.Included=visible.Contains(row);
                Display();
            }),Btn(L("保存已选变更说明", "Save checked changes"), () =>
            {
                if (plan == null) return;
                if (SavePath(ToolFiles.NewName("changes", ".md"), "Markdown|*.md") is string path)
                {
                    if (LocalFiles.Under(plan.CurrentRoot, path) || plan.PreviousRoot != null && LocalFiles.Under(plan.PreviousRoot, path))
                        throw new InvalidDataException(L("请选择源目录以外的位置。", "Save outside the source folders."));
                    ToolFiles.Write(path, plan.Describe()); Exported(path); Say(path);
                }
            }), Btn(L("缺件转待办", "Missing items to task"), () =>
            {
                if (plan == null || plan.Missing(required.Text) is not { Length: > 0 } need) return;
                string title = L("补齐交付资料", "Complete delivery");
                string body = title + Environment.NewLine + string.Join(Environment.NewLine, need.Select(s => "- [ ] " + s));
                if (Confirm(body)) Say(_host.SaveCapturedTask(body, EntryChoice.Literal) ? Loc.Get("Actions.Saved") : Loc.Get("Actions.Failed"));
            })));
        _activate = arg => {
            if(arg is { Source:"observed", Files:{Length:>0} incoming } &&
                incoming.Select(p=>Path.GetDirectoryName(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
                throw new InvalidDataException(L("结果位于多个目录。请按目录分别核对后交付。","The results span multiple folders. Review each folder separately."));
            if(arg?.Recipe is {} recipe)
            {
                required.Text=recipe.RequiredFiles;exclude.Text=recipe.Exclude;Reset();
                if(arg.Files==null){current.Clear();prior.Clear();}
            }
            if(arg?.Files is not {Length:>0} files)return;
            Reset();requested=null;search.Clear();picked.IsChecked=changes.IsChecked=false;
            if(arg.Source=="observed"){
                current.Text=Path.GetDirectoryName(files[0])!;prior.Clear();
                requested=files.Select(p=>Path.GetFileName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Say(L("将只预选本次传入的文件。","Only transferred files will be preselected."));
            }
            else {current.Text=files[^1];prior.Text=files.Length>1?files[0]:"";}
        };
    }

    void OrganizeFiles()
    {
        string[] files = [];
        OrganizationPlan? plan = null;
        StudioResult? undo=null;
        var directory = Input(L("副本目录", "Output folder"));
        var prefix = Input(L("前缀", "Prefix"), max: 80);
        var group = Combo(L("分组", "Group"), [L("不分组", "No grouping"), L("修改月份", "By month"), L("扩展名", "By extension")], 144);
        var date = Check(L("修改日期", "Date"));
        var seq = Check(L("序号", "Number"), true);
        var keep = Check(L("保留原名", "Keep name"), true);
        var move = Check(L("修改原件 · 需确认", "Move originals · confirm"));
        var dest = FolderField(L("副本保存目录", "Folder for copies"), directory);
        var view = List(L("文件名预览", "Rename preview"), 228);
        var msg = Hint(L("拖入文件或点击选择。重名、循环改名和已存在的目标均会阻止执行。",
            "Drop or select files. Conflicts, cycles and existing destinations block execution."));
        var conflicts = Check(L("只看冲突","Conflicts only"));
        var summary = Hint("");
        var inspect = Line(summary,conflicts);
        Button? previewAction=null,applyAction=null;
        inspect.Visibility=Visibility.Collapsed;
        void DisplayPlan()
        {
            if (plan==null)return;
            int count=plan.Rows.Count(s=>s.Conflict);
            summary.Text=(plan.Originals?L("移动原件","Move originals"):L("创建副本","Create copies"))+
                $"   ·   {plan.Rows.Count}   ·   "+ToolFiles.Size(plan.Rows.Sum(r=>r.Bytes))+
                L($"   ·   {count} 个冲突",$"   ·   {count} conflicts");
            summary.SetResourceReference(TextBlock.ForegroundProperty,count!=0 || plan.Originals ? "Danger":"TextSub");
            conflicts.IsEnabled=count>0;
            _owner.UpdatePrimary(previewAction,applyAction,count==0);
            if (count==0)conflicts.IsChecked=false;
            inspect.Visibility=Visibility.Visible;
            view.ItemTemplate=(DataTemplate)_owner.FindResource("BatchRow");
            view.ItemsSource=conflicts.IsChecked==true?plan.Rows.Where(s=>s.Conflict).ToList():plan.Rows;
        }
        conflicts.Click+=(_,_)=>DisplayPlan();
        void Invalidate()
        {
            plan = null;view.ItemTemplate=null; view.ItemsSource = files; dest.IsEnabled = move.IsChecked != true;
            inspect.Visibility=Visibility.Collapsed;
            _owner.UpdatePrimary(previewAction,applyAction,false);
        }
        void Set(string[] chosen)
        {
            if (chosen.Length == 0) return;
            var batch=chosen.Select(ToolFiles.LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(batch.Length>2000)throw new InvalidDataException(Loc.Get("Box.Large"));
            files = batch;
            move.IsChecked=false;
            conflicts.IsChecked=false;
            directory.Text = Path.GetDirectoryName(files[0]) ?? "";
            Invalidate(); Say(files.Length + " · " + L("个文件", "files"));
        }
        BindDrop(view, (f, _) => Set(f));
        prefix.TextChanged += (_, _) => Invalidate(); directory.TextChanged += (_, _) => Invalidate();
        group.SelectionChanged += (_, _) => Invalidate();
        foreach (var c in new[] { date, seq, keep, move }) c.Click += (_, _) => Invalidate();
        previewAction = WorkBtn(L("预览", "Preview"), async token =>
        {
            string dir = directory.Text.Trim(), head = prefix.Text;
            bool byDate = date.IsChecked == true, bySeq = seq.IsChecked == true, retain = keep.IsChecked == true, originals = move.IsChecked == true;
            var grouping = (FileGrouping)group.SelectedIndex;
            var next = await Task.Run(() => new OrganizationPlan(files, dir, head, byDate, bySeq, retain, grouping, originals,token), token);
            token.ThrowIfCancellationRequested();
            plan = next;
            DisplayPlan();
            int count = plan.Rows.Count(s => s.Conflict);
            Say(L($"{plan.Rows.Count} 个文件，{count} 个冲突", $"{plan.Rows.Count} files · {count} conflicts"), count > 0);
        }, true, "PreviewOrganize");
        applyAction = WorkBtn(L("按预览执行", "Apply plan"), async token =>
        {
            if (plan == null || plan.Rows.Any(r => r.Conflict)) throw new InvalidDataException(L("请预览并解决重名。", "Preview and resolve name conflicts."));
            var ready = plan;
            string text = (ready.Originals ? L("这会改动原文件的位置或名称。", "This moves or renames original files.") : L("只创建新副本。", "Create new copies only.")) +
                Environment.NewLine + summary.Text + Environment.NewLine +
                string.Join(Environment.NewLine,ready.Rows.Take(12).Select(r=>r.Description))+
                (ready.Rows.Count>12?Environment.NewLine+L("其余请返回预览核对。","Review the remaining files in the preview."):"");
            if (!Confirm(text)) { Say(Loc.Get("Cancel")); return; }
            try
            {
                undo=await Task.Run(()=>{ready.Apply(token);return ready.Receipt();},token);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _host.Operations.Add(new StudioResult(Guid.NewGuid(),DateTime.Now,"Organize",
                    L("整理未完成 · 请检查源文件","Incomplete batch · review sources"),
                    ready.Rows.Select(r=>r.Source).ToArray(),Failed:true));
                Invalidate();
                throw;
            }
            Track(undo);
            plan = null;
            _owner.UpdatePrimary(previewAction,applyAction,false);
            Say(L("已完成，可撤销最近一批。", "Completed. You can undo the last batch."));
        });
        var undoButton = WorkBtn(Loc.Get("Actions.Undo"), async token =>
        {
            if (undo == null) { Say(L("本窗口没有可撤销的操作。", "Nothing to undo in this window.")); return; }
            if(await Undo(undo,token)){undo=null;Invalidate();}
        });
        _owner.UpdatePrimary(previewAction,applyAction,false);
        Add(Row(Btn(L("选择文件", "Select files"), () => Set(PickMany())), date, seq, keep, move),
            Line(Field(L("命名前缀", "Name prefix"), prefix), Field(L("分组目录", "Group into"), group)), dest, msg, inspect,view,
            Row(previewAction, applyAction, undoButton,Btn(L("复制对照表","Copy plan"),()=>{
                if(plan==null)throw new InvalidDataException(L("请先预览。","Preview first."));
                Copy(new TextTable([L("原路径","Source"),L("目标路径","Target"),L("状态","State")],
                    view.Items.Cast<OrganizeStep>().Select(r=>new[]{r.Source,r.Destination,r.Conflict?L("冲突","Conflict"):L("可用","Ready")}).ToList()).Delimited(safe:true));
            })));
        _activate = arg => { if (arg?.Files != null) Set(arg.Files); };
    }

    void DiskChanges()
    {
        var store = new LocalRecord<List<DiskSnapshot>>("disk-history", JournalContext.Default.ListDiskSnapshot);
        var path = Input(L("目录", "Folder"));
        var view = List(L("按子目录统计", "Subfolder totals"), 250);
        var summary = Hint("");
        var label = Hint("");
        var history = Combo(L("上次基准", "Baseline"), Array.Empty<object>());
        var scope = Combo(L("变化分类","Show changes"),[L("全部","All"), L("仅增长","Grew"), L("仅减少","Shrank"), L("有变化","Changed")],126);
        var sort = Combo(L("统计排序","Sort totals"),[L("按增量","Growth"),L("按当前占用","Current size"),L("按变化幅度","Magnitude")],142);
        var search = Input(L("筛选子目录","Filter folders"),max:160);
        var filterBar=Line(SearchField(search),scope,sort);
        filterBar.Visibility=Visibility.Collapsed;
        view.ItemTemplate=(DataTemplate)_owner.FindResource("GrowthRow");
        DiskSnapshot? current = null;
        GrowthLine[] lines=[];
        var parents=new Stack<string>();
        bool navigating=false;
        var strip=new Grid{Height=7,Margin=new Thickness(0,2,8,7)};
        var first=new ColumnDefinition();
        var second=new ColumnDefinition();
        strip.ColumnDefinitions.Add(first);
        strip.ColumnDefinitions.Add(second);
        var increase=new Border{CornerRadius=new CornerRadius(3)};
        var decrease=new Border{CornerRadius=new CornerRadius(3)};
        Grid.SetColumn(decrease,1);
        strip.Children.Add(increase);strip.Children.Add(decrease);
        var visible=Hint("");
        GrowthLine? top=null;
        var locate=Btn(L("定位最大项","Show largest"),()=>{
            if(top==null || !view.Items.Contains(top))return;
            view.SelectedItem=top;
            view.ScrollIntoView(top);
            view.Focus();
            view.BringIntoView();
        },id:"LocateLargest");
        var chart=Stack(Line(visible,locate),strip);
        chart.Visibility=Visibility.Collapsed;
        CancellationTokenSource? filtering=null;
        _dispose.Add(()=>filtering?.Cancel());
        void ShowRows(DiskBreakdown result)
        {
            view.ItemsSource=result.Rows;
            chart.Visibility=Visibility.Visible;
            var leader=top=result.Largest;
            bool compared=leader?.Prior!=null;
            bool changed=result.Added>0||result.Removed>0;
            bool canLocate=leader!=null && (compared ? changed:result.Size>0);
            locate.Visibility=strip.Visibility=Vis(canLocate);
            var caption=L($"当前 {result.Rows.Length} / {lines.Length} 项  ·  ","Showing "+result.Rows.Length+" / "+lines.Length+"  ·  ");
            visible.Text=leader==null ? L("没有匹配的目录","No matching folders") : caption+
                (compared?L("增长 ","Grew ")+ToolFiles.Size(result.Added)+L("   ·   减少 ","   ·   Shrank ")+ToolFiles.Size(result.Removed):
                    L("占用 ","Total ")+ToolFiles.Size(result.Size));
            locate.ToolTip=leader?.ToString();
            if(!canLocate)return;
            long a=compared?result.Added:leader!.Bytes;
            long b=compared?result.Removed:result.Size-a;
            double ratio=a/(a+(double)b);
            first.Width=new GridLength(ratio,GridUnitType.Star);
            second.Width=new GridLength(1-ratio,GridUnitType.Star);
            increase.SetResourceReference(Border.BackgroundProperty,"Accent");
            decrease.SetResourceReference(Border.BackgroundProperty,compared?"Success":"Line");
            strip.ToolTip=compared?visible.Text:leader!.Name+"   ·   "+ToolFiles.Size(leader.Bytes)+"   ·   "+ratio.ToString("P1");
            System.Windows.Automation.AutomationProperties.SetName(strip,strip.ToolTip.ToString()!);
        }
        async void ApplyFilter(bool delayed=false, bool reveal=false)
        {
            filtering?.Cancel();
            if(current==null)return;
            var snapshot=lines;
            var filter=search.Text.Trim();
            int chosenScope=scope.SelectedIndex, order=sort.SelectedIndex;
            using var pending=filtering=new CancellationTokenSource();
            var token=pending.Token;
            try
            {
                if(snapshot.Length<2500)
                {
                    ShowRows(DiskBreakdown.Filter(snapshot,filter,chosenScope,order,token));
                    if(reveal)RevealResult(filterBar,160);
                    return;
                }
                top=null;view.ItemsSource=null;
                chart.Visibility=Visibility.Visible;
                strip.Visibility=locate.Visibility=Visibility.Collapsed;
                visible.Text=L("筛选中…","Filtering…");
                if(delayed)await Task.Delay(120,token);
                var result=await Task.Run(()=>DiskBreakdown.Filter(snapshot,filter,chosenScope,order,token),token);
                if(Alive && pending==filtering && !token.IsCancellationRequested)
                {
                    ShowRows(result);
                    if(reveal)RevealResult(filterBar,160);
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){}
            catch(Exception ex){if(Alive && pending==filtering)_owner.Error(ex);}
            finally { if(filtering==pending)filtering=null; }
        }
        scope.SelectionChanged+=(_,_)=>ApplyFilter();
        sort.SelectionChanged+=(_,_)=>ApplyFilter();
        search.TextChanged+=(_,_)=>ApplyFilter(true);
        void Update() { history.ItemsSource = store.Value; history.SelectedIndex = -1; }
        Update();
        history.SelectionChanged += (_, _) =>
        {
            if(history.SelectedItem is not DiskSnapshot s)return;
            if(current!=null && string.Equals(current.Root,s.Root,StringComparison.OrdinalIgnoreCase))
                _=Run(token=>Display(current,token));
            else path.Text=s.Root;
        };
        path.TextChanged += (_, _) =>
        {
            if(!navigating)parents.Clear();
            ClearResults();
            scope.SelectedIndex=0;search.Clear();summary.Text=label.Text=""; view.ItemsSource=null;
            if(history.SelectedItem is DiskSnapshot selected && !string.Equals(path.Text, selected.Root,StringComparison.OrdinalIgnoreCase))history.SelectedIndex=-1;
        };
        void ClearResults()
        {
            filtering?.Cancel();
            current=null;lines=[];top=null;
            chart.Visibility=filterBar.Visibility=Visibility.Collapsed;
            view.ItemsSource=null;
            summary.Text=label.Text="";
        }
        async Task Display(DiskSnapshot scan,CancellationToken token)
        {
            var previous=history.SelectedItem is DiskSnapshot basis && basis.When!=scan.When && basis.Root.Equals(scan.Root,StringComparison.OrdinalIgnoreCase)?basis:
                store.Value.FirstOrDefault(s=>s.When!=scan.When && s.Root.Equals(scan.Root,StringComparison.OrdinalIgnoreCase));
            ClearResults();
            var data=await Task.Run(()=>
            {
                var rows=scan.Lines(previous);
                token.ThrowIfCancellationRequested();
                return (rows, size:scan.Sizes.Values.Sum(),prior:previous?.Sizes.Values.Sum()??0);
            },token);
            token.ThrowIfCancellationRequested();
            if(!Alive)return;
            summary.Text = ToolFiles.Size(data.size) + " · " + L($"{scan.Files} 个文件，跳过 {scan.Skipped} 项", $"{scan.Files} files, {scan.Skipped} skipped");
            label.Text=previous==null?L("无可比基准。保存后下次扫描可看变化。","No baseline yet. Save this scan for comparison."):
                L("子目录   ·   原占用   /   现占用   /   变化   ·   双击下钻","Folder   ·   Previous / Current / Delta   ·   Double-click to explore")+"    "+previous.When.ToString("g");
            if(previous!=null && (scan.Skipped>0||previous.Skipped>0))label.Text+=L(" · 范围不完整，仅供参考"," · Coverage incomplete");
            lines=data.rows;
            filterBar.Visibility=Visibility.Visible;
            scope.IsEnabled=previous!=null;
            if(previous==null)scope.SelectedIndex=0;
            if(previous!=null)
            {
                long net=data.size-data.prior;
                summary.Text+=L(" · 净变化 "," · Net ")+(net>0?"+":"")+ToolFiles.Size(net);
            }
            current=scan;
            ApplyFilter(reveal:true);
            Say(summary.Text);
        }
        var analyze=WorkBtn(L("扫描并对比", "Scan and compare"), async token =>
            {
                string dir = path.Text.Trim();
                ClearResults();
                var snap = await Task.Run(() => DiskSnapshot.Scan(dir, token), token);
                token.ThrowIfCancellationRequested();
                await Display(snap,token);
            },true,"DiskScan");
        void Navigate(string folder)
        {
            navigating=true;
            try { history.SelectedIndex=-1; path.Text=folder; }
            finally { navigating=false; }
            analyze.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        view.MouseDoubleClick+=(_,_)=>Safe(()=>{
            if(current==null||view.SelectedItem is not GrowthLine row||row.Folder==".")return;
            string next=Path.Combine(current.Root,ToolFiles.Leaf(row.Folder));
            if(!Directory.Exists(next))throw new DirectoryNotFoundException(next);
            parents.Push(current.Root);Navigate(next);
        });
        Add(FolderField(L("选择本地目录","Local folder"),path),
            Field(L("对照基准 · 每个目录保留最近 5 次","Baseline · last five per folder"),history),
            Row(analyze,Btn(L("上一级","Back"),()=>{
                if(!parents.TryPop(out var previous))return;
                Navigate(previous);
            }),
            WorkBtn(L("保存为基准", "Save baseline"), async token =>
            {
                if (current == null) return;
                if(store.Value.Count(s=>s.Root.Equals(current.Root,StringComparison.OrdinalIgnoreCase))>=5 &&
                    !Confirm(L("保存并替换最早的基准？","Replace the oldest of five baselines?")))return;
                var saved=current;
                store.Save(DiskSnapshot.Retain(store.Value,saved)); Update();
                await Display(saved,token);Say(Loc.Get("Actions.Saved"));
            }), Btn(L("打开目录", "Open folder"), () => OpenLocation(path.Text.Trim())),
            Btn(L("复制统计", "Copy totals"), () =>
            {
                if(view.Items.Count==0)throw new InvalidDataException(Loc.Get("Box.Empty"));
                Copy(visible.Text+Environment.NewLine+string.Join(Environment.NewLine,view.Items.Cast<GrowthLine>()));
            })),
            summary,label,filterBar,chart,view,Row(WorkBtn(L("导出当前统计 CSV","Export visible CSV"),async token=>
            {
                if(current==null||view.ItemsSource is not GrowthLine[]{Length:>0} rows)throw new InvalidDataException(Loc.Get("Box.Empty"));
                if(SavePath(ToolFiles.NewName("usage",".csv"),"CSV|*.csv") is not string file)return;
                if(LocalFiles.Under(current.Root,file))throw new InvalidDataException(L("请保存到扫描目录以外。","Save outside the scanned folder."));
                string[] headers=[L("子目录","Folder"),L("原字节","Previous bytes"),L("当前字节","Current bytes"),L("变化字节","Delta bytes")];
                await Task.Run(()=>
                {
                    var table=new TextTable(headers,rows.Select(r=>{
                        token.ThrowIfCancellationRequested();
                        return new[]{r.Name,r.Prior?.ToString()??"",r.Bytes.ToString(),r.Prior.HasValue?r.Delta.ToString():""};
                    }).ToList());
                    string value=table.Delimited(',',true);
                    token.ThrowIfCancellationRequested();
                    ToolFiles.Write(file,value,true);
                },token);
                Exported(file);Say(file);
            })),Hint(L("只读扫描。目录链接、离线占位符和无法访问的项目不计入占用。", "Read only. Linked, offline and inaccessible items are excluded.")));
        _activate = arg => { if (arg?.Files?.FirstOrDefault() is string dir) path.Text = dir; };
    }

    void Locations()
    {
        var store = new LocalRecord<List<string>>("folder-pins", JournalContext.Default.ListString);
        var path = Input(L("文件夹", "Folder"));
        var filter = Input(L("文件名或相对路径 · *.pdf -草稿", "Name or path · *.pdf -draft"), max: 200);
        var list = List(L("位置", "Locations"), 240, true);
        var sort = Combo(L("排序", "Sort"),[L("按名称","Name"), L("最近修改","Recent"), L("体积最大","Largest")],126);
        var info = Hint("");
        var options = new WrapPanel { Visibility=Visibility.Collapsed };
        LocalFiles.SearchEntry[]? found = null;
        bool selecting = false;
        string[] Favorites() => store.Value.Concat(new[] { _host.ToolSettings.MdSearchFolder }.Concat(_host.ToolSettings.RecentFiles
            .Select(x => Path.GetDirectoryName(x) ?? ""))).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        void Refresh()
        {
            found = null;
            list.SelectedItems.Clear();
            list.ItemTemplate = null;
            list.ItemsSource = Favorites();
            options.Visibility = Visibility.Collapsed;
            info.Text = L("收藏在前，最近的笔记目录在后。","Pinned folders first, then recent note folders.");
        }
        string Target() => list.SelectedItem switch
        {
            LocalFiles.SearchEntry entry => entry.FullName,
            string folder => folder,
            _ => path.Text.Trim()
        };
        string[] Picked() => list.SelectedItems.OfType<LocalFiles.SearchEntry>().Select(f=>f.FullName).ToArray();
        void Open()
        {
            string file = Target();
            LocalFiles.Validate(file);
            OpenLocation(file, File.Exists(file));
        }
        void Peek()
        {
            var files=Picked();
            if(files.Length>0)Go("Peek",new ToolInput(Files:files));else Open();
        }
        void Display()
        {
            if(found==null)return;
            var picked=Picked().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sample=found.Take(500);
            var order=sort.SelectedIndex switch
            {
                1 => sample.OrderByDescending(f=>f.Changed),
                2 => sample.OrderByDescending(f=>f.Bytes),
                _ => sample.OrderBy(f=>f.Name,StringComparer.CurrentCultureIgnoreCase)
            };
            var shown=order.ThenBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase).ToList();
            list.ItemTemplate=(DataTemplate)_owner.FindResource("SearchFile");
            list.ItemsSource=shown;
            foreach(var row in shown.Where(r=>picked.Contains(r.FullName)))list.SelectedItems.Add(row);
            if(list.SelectedItems.Count==0 && shown.Count>0)list.SelectedIndex=0;
            options.Visibility=Vis(shown.Count>0);
        }
        var find = WorkBtn(L("查找文件", "Find files"), async token =>
        {
            var dir = ToolFiles.LocalPath(path.Text.Trim());
            var term = Required(filter.Text, L("文件名", "File name"));
            var skip = new List<string>();
            var hits=await Task.Run(()=>LocalFiles.Search(dir,term,skip,token),token);
            token.ThrowIfCancellationRequested();
            found=hits;
            Display();
            info.Text = (found.Length > 500 ? L("显示首 500 项","Showing first 500") : L($"找到 {found.Length} 项",$"{found.Length} matches")) +
                "   ·   " + L("跳过", "Skipped") + " " + skip.Count;
            info.ToolTip=skip.Count==0?null:string.Join(Environment.NewLine,skip.Take(30));
            Say(info.Text);
        },true,"FindFiles");
        filter.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=System.Windows.Input.Key.Enter)return;
            e.Handled=true;
            if(!e.IsRepeat && find.IsEnabled)find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        filter.TextChanged+=(_,_)=>{if(found!=null)Refresh();};
        path.TextChanged+=(_,_)=>{if(!selecting){if(found!=null)Refresh();else list.SelectedItems.Clear();}};
        sort.SelectionChanged+=(_,_)=>Display();
        list.MouseDoubleClick += (_, _) => Safe(Open);
        list.PreviewKeyDown+=(_,e)=>{
            if(e.Key==System.Windows.Input.Key.Space){e.Handled=true;Safe(Peek);}
            else if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;Safe(Open);}
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not string dir) return;
            selecting=true;
            try { path.Text=dir; } finally { selecting=false; }
        };
        options.Children.Add(Btn(L("快看 · 空格","Preview · Space"),Peek));
        options.Children.Add(Btn(L("交给工具","Use tools"),()=>{
            var files=Picked();
            if(files.Length==0)throw new InvalidDataException(Loc.Get("Box.Empty"));
            Go("Actions",new ToolInput(Files:files));
        }));
        options.Children.Add(Btn(Loc.Get("Quick.Inbox"),()=>ToInbox(Picked())));
        options.Children.Add(Btn(L("相对路径","Relative paths"),()=>{
            var baseDir=ToolFiles.LocalPath(path.Text.Trim());
            var files=Picked();
            if(files.Length==0||files.Any(file=>!LocalFiles.Under(baseDir,file)))throw new InvalidDataException(Loc.Get("Box.Local"));
            Copy(string.Join(Environment.NewLine,files.Select(file=>Path.GetRelativePath(baseDir,file))));
        }));
        Refresh();
        Add(FolderField(L("常用文件夹或搜索根目录", "Favorite folder or search root"), path),
            Row(Btn(L("收藏路径", "Pin folder"), () =>
            {
                string dir = Path.TrimEndingDirectorySeparator(ToolFiles.LocalPath(path.Text.Trim()));
                LocalFiles.Validate(dir);
                if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(dir);
                store.Save([dir, .. store.Value.Where(f => !Path.TrimEndingDirectorySeparator(f).Equals(dir, StringComparison.OrdinalIgnoreCase))]);
                Refresh(); Say(Loc.Get("Actions.Saved"));
            }), Btn(L("取消收藏", "Unpin"), () =>
            {
                if (list.SelectedItem is string dir && store.Value.Contains(dir))
                { store.Save(store.Value.Where(f => f != dir).ToList()); Refresh(); Say(Loc.Get("Actions.Saved")); }
            }), Btn(L("收藏与笔记目录", "Pinned and recent"), Refresh)),
            Line(SearchField(filter),sort,find),info,list,options,
            Row(Btn(L("复制选中路径", "Copy paths"), () =>
                Copy(Picked() is {Length:>0} selected?string.Join(Environment.NewLine,selected):Target())),
                Btn(L("复制所在文件夹", "Copy folder"), () => { string f = Target(); Copy(File.Exists(f) ? Path.GetDirectoryName(f)! : f); }),
                Btn(L("打开位置", "Show location"), Open)),
            Hint(L("按空格分隔多个关键词。仅在点击查找或按回车后扫描指定目录。Ctrl 多选，空格快看，回车定位。",
                "Use space-separated terms. Search runs only on request. Ctrl-select files, Space to preview, Enter to locate.")));
        _activate = arg =>
        {
            if (arg?.Files?.FirstOrDefault() is string dir)
            {
                path.Text = dir;
                Refresh();
            }
        };
    }
}
