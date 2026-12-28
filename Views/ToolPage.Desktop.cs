using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildDesktop(string id)
    {
        if (id == "Layout") Layouts();
        if (id == "Pin") PinReference();
        if (id == "Present") Present();
    }

    void Layouts()
    {
        var store = new LocalRecord<List<LayoutPreset>>("window-layouts", JournalContext.Default.ListLayoutPreset);
        var name = Input(L("布局名称", "Layout name"), max: 70);
        var source = List(L("运行中的窗口", "Running windows"), 128, true);
        source.Visibility = Visibility.Collapsed;
        var select = Combo(L("选择布局", "Layout"), Array.Empty<object>());
        var preview = List(L("位置预览", "Placement preview"), 144);
        var map = new LayoutMap();
        map.Pick+=at=>
        {
            if(at<0 || at>=preview.Items.Count)return;
            preview.SelectedIndex=at;
            preview.ScrollIntoView(preview.SelectedItem);
        };
        var target = Combo(L("对应窗口", "Assign window"), Array.Empty<object>());
        var savedTitle = Hint("");
        var sideBySide = new Grid();
        sideBySide.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        sideBySide.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        Grid.SetColumn(preview, 1);
        sideBySide.Children.Add(map);
        sideBySide.Children.Add(preview);
        List<DesktopWindow> running = [];
        IReadOnlyList<MonitorDisplayInfo> screens = [];
        List<LayoutSlot> plan = [];
        var tileTools=new WrapPanel {Visibility=Visibility.Collapsed};
        var stacked=Check(L("上下优先","Stack vertically"));
        var rotate=Btn(L("轮换位置","Rotate positions"),()=>{},id:"RotateTiles");
        rotate.Visibility=Visibility.Collapsed;
        var note=Hint("");
        void PickSlot()
        {
            map.Update(screens, plan, preview.SelectedIndex);
            if (preview.SelectedItem is not LayoutSlot slot)
            {
                savedTitle.Text = "";
                target.ItemsSource = null;
                return;
            }
            savedTitle.Text = L("原窗口", "Saved window") + "  ·  " + slot.Spot.Caption;
            target.ItemsSource = new object[] { L("跳过此位置", "Skip position") }.Concat(
                running.Where(w => string.Equals(w.Program, slot.Spot.Program, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (slot.Selected == null) target.SelectedIndex = 0; else target.SelectedItem = slot.Selected;
        }
        var assign = Btn(L("指定窗口", "Assign"), () =>
        {
            if (preview.SelectedIndex < 0 || target.SelectedIndex < 0) return;
            int slot = preview.SelectedIndex;
            DesktopLayout.Assign(plan, slot, target.SelectedItem as DesktopWindow);
            preview.Items.Refresh();
            preview.SelectedIndex = slot; PickSlot();
            Say(L("位置已更新，请核对后再应用。", "Selection updated. Review before applying."));
        });
        var diagram = Stack(sideBySide, savedTitle, Line(target, assign));
        diagram.Visibility = Visibility.Collapsed;
        void ResetPlan()
        {
            running = []; screens = []; plan = [];
            preview.ItemsSource = null; diagram.Visibility = rotate.Visibility = Visibility.Collapsed;
            note.Text="";
            PickSlot();
        }
        preview.SelectionChanged += (_, _) => PickSlot();
        List<LayoutMove>? undo = null;
        void Refresh() { select.ItemsSource = store.Value; select.SelectedIndex = store.Value.Count > 0 ? 0 : -1; }
        Refresh();
        select.SelectionChanged += (_, _) => ResetPlan();
        var list = Btn(L("刷新窗口列表", "Refresh windows"), () =>
        {
            ResetPlan();
            source.ItemsSource = DesktopLayout.Windows();
            source.Visibility = Vis(source.Items.Count > 0);
            tileTools.Visibility=source.Visibility;
            Say(L("按 Ctrl 多选窗口。只保存所选窗口的标题、程序路径和位置。", "Ctrl-select windows. Only selected titles, paths and positions are stored."));
        });
        void TilePreview(bool shift)
        {
            var chosen=source.SelectedItems.Cast<DesktopWindow>().ToList();
            if (chosen.Count is <2 or >4)throw new InvalidDataException(L("请按住 Ctrl 选择 2～4 个窗口。","Ctrl-select two to four windows."));
            if(chosen.Any(w=>!DesktopLayout.Same(w)))throw new InvalidDataException(Loc.Get("Actions.Stale"));
            screens=MonitorPlacement.EnumerateMonitors();
            var screen=MonitorPlacement.ComputeCustomOffsetFromWindowRect(screens,chosen[0].Bounds).Target;
            if (shift && plan.Count==chosen.Count && plan.All(s=>s.Selected!=null))
                chosen=plan.Skip(1).Concat(plan.Take(1)).Select(s=>s.Selected!).ToList();
            running=chosen;
            plan=DesktopLayout.Tile(chosen,screen,stacked.IsChecked==true);
            preview.ItemsSource=plan;preview.SelectedIndex=0;
            diagram.Visibility=rotate.Visibility=Visibility.Visible;
            note.Text=L("分屏预览 · 第一扇窗口所在屏幕","Tile preview · first window's display")+"    "+screen.DeviceName;
            Say(L("可轮换位置或点示意图核对。确认前不会移动窗口。","Rotate positions or select a tile to review it. No moves until confirmation."));
        }
        rotate.Click+=(_,_)=>Safe(()=>TilePreview(true));
        source.SelectionChanged+=(_,_)=>ResetPlan();
        stacked.Click+=(_,_)=>ResetPlan();
        tileTools.Children.Add(Btn(L("分屏预览","Tile preview"),()=>TilePreview(false),id:"TilePreview"));
        tileTools.Children.Add(stacked);
        tileTools.Children.Add(rotate);
        var save = Btn(L("保存布局", "Save layout"), () =>
        {
            var monitors = MonitorPlacement.EnumerateMonitors();
            string title = Required(name.Text, L("布局名", "Layout name"));
            var chosen = source.SelectedItems.OfType<DesktopWindow>().ToList();
            if (chosen.Count == 0) throw new InvalidDataException(L("请先选择窗口。", "Select windows first."));
            var items = new List<WindowSpot>();
            foreach (var item in chosen)
            {
                if (!DesktopLayout.Same(item) || DesktopLayout.Describe(item.Handle) is not { } window ||
                    item.Caption != window.Caption) throw new InvalidDataException(Loc.Get("Actions.Stale"));
                items.Add(DesktopLayout.Capture(window, monitors));
            }
            var keep = store.Value.Where(s => !string.Equals(s.Name, title, StringComparison.OrdinalIgnoreCase)).ToList();
            if (keep.Count < store.Value.Count && !Confirm(L("替换同名布局？", "Replace this layout?"))) return;
            store.Save([new(title, items), .. keep]); Refresh(); ResetPlan(); Say(Loc.Get("Actions.Saved"));
        }, true);
        var check = Btn(L("预览位置" , "Preview positions"), () =>
        {
            if (select.SelectedItem is not LayoutPreset preset) return;
            ResetPlan();
            running = DesktopLayout.Windows();
            screens = MonitorPlacement.EnumerateMonitors();
            plan = DesktopLayout.Plan(preset, running, screens);
            preview.ItemsSource = plan;
            preview.SelectedIndex = plan.Count == 0 ? -1 : 0;
            diagram.Visibility = Vis(plan.Count > 0);
            int count = plan.Count(s => s.Selected != null);
            Say(L($"已匹配 {count} 个，跳过 {plan.Count - count} 个。可逐项指定窗口。",
                $"{count} matched, {plan.Count - count} skipped. Select a position to assign a window."));
        });
        var restore = WorkBtn(L("应用预览", "Apply positions"), async token =>
        {
            var moves = plan.Select(s => s.Move).OfType<LayoutMove>().ToList();
            if (!screens.SequenceEqual(MonitorPlacement.EnumerateMonitors())) ResetPlan();
            if (plan.Count == 0 || moves.Count == 0)
                throw new InvalidDataException(L("请先预览并核对窗口。", "Preview and verify windows first."));
            if (!Confirm(L("只移动预览中的窗口，保留其他窗口。", "Move only the windows shown in the preview?")+
                Environment.NewLine+string.Join(Environment.NewLine,moves))) { Say(Loc.Get("Cancel")); return; }
            if(!screens.SequenceEqual(MonitorPlacement.EnumerateMonitors())){ResetPlan();throw new InvalidDataException(Loc.Get("Actions.Stale"));}
            undo = await DesktopLayout.ApplyAsync(moves, token);
            ResetPlan();
            Say(L("已调整", "Moved") + " " + undo.Count + " / " + moves.Count);
        }, true);
        Add(Hint(L("刷新后按 Ctrl 多选窗口，记录所选窗口的标题、程序路径和位置，不截屏。", "Ctrl-select windows to save their titles, program paths and positions without screenshots.")),
            Line(name, list, save), source,tileTools,note,
            Heading(L("已保存的布局", "Saved layouts")), Line(select, check, Btn(L("移除", "Remove"), () =>
            {
                if (select.SelectedItem is LayoutPreset p && Confirm(L("从列表中移除此布局？", "Remove this layout?")))
                { store.Save(store.Value.Where(x => x != p).ToList()); Refresh(); ResetPlan(); }
            })), diagram, Row(restore, WorkBtn(Loc.Get("Actions.Undo"), async token =>
            {
                if (undo == null) { Say(L("暂无操作", "Nothing to undo.")); return; }
                var prior = undo; undo = null; var applied = await DesktopLayout.ApplyAsync(prior, token);
                Say(L("已复原", "Restored") + " " + applied.Count + " / " + prior.Count);
            })), Hint(L("已关闭、最小化、受限或无法唯一匹配的窗口将跳过。显示器断开后会回到可用工作区。",
                "Closed, minimized, restricted or ambiguous windows are skipped. A missing display falls back to an available work area.")));
        _activate=arg=>{
            if(arg is not {Source:"scene",Title:{} chosen})return;
            var targetPreset=store.Value.FirstOrDefault(p=>p.Name==chosen);
            if(targetPreset==null)throw new InvalidDataException(Loc.Get("Box.Missing"));
            select.SelectedItem=targetPreset;
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
    }

    void Present()
    {
        var minutes = Input(L("分钟", "Minutes"), "20", 106);
        var effect = Combo(L("效果", "Overlay"), [L("仅倒计时", "Timer only"), L("光标高亮", "Pointer ring"), L("聚光", "Spotlight")], 190, 1);
        var title = Label("20:00", 44, true, "Accent", new Thickness(14, 14, 0, 6));
        var summary=Hint("");
        _activate=_=>summary.Text=L($"将隐藏 {_host.Pins.Count(p=>p.IsVisible)} 个贴窗和已打开的 JeffBox 界面。演示时不会展开待办标题。",
            $"Hides {_host.Pins.Count(p=>p.IsVisible)} references and JeffBox windows. Task names stay hidden.");
        var tip = Hint(L("演示结束后，等待中的待办提醒会继续显示。", "Queued task reminders resume when the presentation ends."));
        minutes.TextChanged += (_, _) => title.Text = int.TryParse(minutes.Text, out int n) && n is > 0 and <= 360 ? $"{n:00}:00" : "—";
        Add(Sheet(Stack(title, tip)), Row(Field(L("持续分钟数", "Minutes"), minutes), Field(L("指针效果", "Pointer effect"), effect)),
            Heading(L("隐私范围", "Privacy")),summary,
            Hint(L("演示期间会收起 JeffBox 主窗口、工具箱、专注条、贴窗与速记，暂停 JeffBox 通知。其他应用仍可显示通知。",
                "Hides JeffBox windows, pins and reminders. Other applications can still show notifications.")),
            Hint(L("倒计时归零后仍会保护隐私。点击「结束演示」或托盘同名菜单恢复窗口。", "Privacy stays on at 00:00. Use End presentation on the timer or tray to restore windows.")),
            Row(Btn(L("开始演示", "Start presentation"), () => _host.StartPresentation(Number(minutes, 1, 360), effect.SelectedIndex), true, "StartPresentation")));
    }

    void PinReference()
    {
        var group = Input(L("贴窗分组", "Group"), L("临时", "Temporary"), max: 34);
        LocalizeDefault(group, () => true);
        var text = Input(L("参考文字", "Reference text"), lines: 4, max: QuickCapture.MaxLength);
        bool typed = false;
        string? beforeOcr = null;
        _draft = () => typed;
        text.TextChanged += (_, _) => typed = text.Text.Length > 0;
        var windows = Combo(L("来源窗口", "Window"), Array.Empty<object>());
        var pins = Combo(L("已打开的贴窗", "Open references"), Array.Empty<object>());
        var source = Combo(L("类型", "Source"), [L("文字与图片", "Text or image"), L("窗口局部", "Live area")], 173);
        var preview = new Image { MaxHeight = 195, Stretch = Stretch.Uniform };
        var nums = new[] { "0", "0", "100", "100" }.Select((v, i) => Input(
            new[] { L("左", "Left"), L("上", "Top"), L("宽", "Width"), L("高", "Height") }[i] + " %", v, 86)).ToArray();
        BitmapSource? image = null;
        void Load(BitmapSource bmp) { image = ToolRaster.Detach(bmp); preview.Source = image; Say($"{image.PixelWidth} × {image.PixelHeight}"); }
        void AddPin(string? raw, BitmapSource? photo, DesktopWindow? app, Rect area)
        {
            var pin = new ReferenceWindow(Required(group.Text, L("分组", "Group")), raw, photo, app, area);
            _host.AddReference(pin);
            if (raw != null) typed = false;
            Reload();
        }
        void Reload()
        {
            pins.ItemsSource = _host.Pins.Select((p, i) => new PinChoice(p, $"{i + 1} · {p.GroupName} · " + (p.Passing ?
                L("穿透", "Pass through") : p.IsVisible ? L("显示", "Visible") : L("隐藏", "Hidden")))).ToArray();
            pins.SelectedIndex = pins.Items.Count - 1;
        }
        var still = Stack(Field(L("参考文字", "Text"), text),
            Row(Btn(L("贴文字", "Pin text"), () => AddPin(Required(text.Text, L("文字", "Text")), null, null, default), true),
                Btn(L("粘贴图片", "Paste image"), () => Load(AppClipboard.GetImage() ?? throw new InvalidDataException(Loc.Get("Box.Empty")))),
                Btn(L("选图片", "Open image"), () => { if (PickMany(SourcePicture.Filter, false).FirstOrDefault() is string f) Load(new SourcePicture(f).Load()); }),
                AsyncBtn(L("截取区域", "Capture region"), async () =>
                {
                    if (AppPaths.IsSandbox) { Say(L("试用模式仅支持选图片或粘贴。", "Use paste or open in preview.")); return; }
                    _owner.Hide();
                    try
                    {
                        await Task.Delay(130);
                        if (!Alive) return;
                        var grab = new DesktopOverlay(true);
                        if (grab.ShowDialog() == true)
                        {
                            await Task.Delay(100);
                            Load(DesktopOverlay.Grab(grab.Area));
                        }
                    }
                    finally { if (Alive) { _owner.Show(); _owner.Activate(); } }
                })), preview, Row(
                Btn(L("贴图片", "Pin image"), () => { if (image != null) AddPin(null, image, null, default); else Say(Loc.Get("Box.Empty")); }, true),
                WorkBtn(L("本机 OCR → 文字", "Local OCR → text"), async token =>
                {
                    if (image == null) throw new InvalidDataException(Loc.Get("Box.Empty"));
                    if (text.Text.Length > 0 && !Confirm(L("替换输入框中的文字？", "Replace the text above?"))) { Say(Loc.Get("Cancel")); return; }
                    var png = await OnSta(() => ToolRaster.Encode(image), token);
                    var result = await OfflineMedia.ReadPicture(png, token);
                    if (result.Length == 0) { Say(L("没有识别到文字，原内容已保留。","No text recognized. Existing text kept."),true);return; }
                    if (result.Length > QuickCapture.MaxLength) throw new InvalidDataException(Loc.Get("Box.Large"));
                    beforeOcr = text.Text;
                    text.Text = result;
                    Say(L("识别结果仅供核对，请确认数字和时间。", "Verify recognized text, especially numbers and times."));
                }), Btn(L("复制文字", "Copy text"), () => Copy(text.Text)),
                Btn(L("文字转速记", "Save quick note"), () => {SaveNote(text.Text);typed=false;}),
                Btn(L("恢复识别前文字","Restore pre-OCR text"),()=>{
                    if(beforeOcr==null){Say(L("暂无可恢复的文字。","No previous text."));return;}
                    if(!Confirm(L("用识别前的文字替换当前内容？","Replace current text with the text from before OCR?")))return;
                    text.Text=beforeOcr;
                    beforeOcr=null;
                })));
        BindDrop(preview, (files, _) => { if (files.Length != 0) Load(new SourcePicture(files[0]).Load()); });
        var live = Stack(Line(windows, Btn(L("刷新可见窗口", "Refresh windows"), () =>
        {
            var list = DesktopLayout.Windows();
            windows.ItemsSource = list; windows.SelectedIndex = list.Count > 0 ? 0 : -1;
            Say(L("可用窗口", "Available windows") + " · " + list.Count);
        })), Row(nums.Select(t => Field(t.ToolTip.ToString()!, t)).ToArray()),
            Hint(L("裁剪坐标按来源窗口宽高的百分比填写。预览只读，双击回到原窗口。部分受保护或最小化窗口可能无法显示。",
                "Crop using percentages of the window size. Double-click the read-only view to return. Some windows cannot be previewed.")),
            Row(AsyncBtn(L("直接框选","Draw crop"),async()=>{
                if(AppPaths.IsSandbox)throw new InvalidDataException(L("试用资料中请使用百分比。","Use percentages in preview mode."));
                if(windows.SelectedItem is not DesktopWindow target || !DesktopLayout.Same(target))
                    throw new InvalidDataException(Loc.Get("Actions.Stale"));
                _owner.Hide();
                try
                {
                    DesktopLayout.Activate(target);
                    await Task.Delay(220);
                    if(!Alive || DesktopLayout.Describe(target.Handle) is not {} before)return;
                    var overlay=new DesktopOverlay(true);
                    if(overlay.ShowDialog()!=true || !Alive)return;
                    if(!DesktopLayout.Same(target) || DesktopLayout.Describe(target.Handle)?.Bounds!=before.Bounds)
                        throw new InvalidDataException(Loc.Get("Actions.Stale"));
                    var values=DesktopLayout.CropPercent(before.Bounds,overlay.Area);
                    for(int i=0;i<4;i++)nums[i].Text=values[i].ToString();
                    Say(L("已填入框选比例，确认后点击贴窗口局部。","Review the percentages, then pin the live area."));
                }
                finally{if(Alive && !_host.Presenting){_owner.Show();_owner.Activate();}}
            }),Btn(L("贴窗口局部", "Pin live area"), () =>
            {
                if (windows.SelectedItem is not DesktopWindow app || !DesktopLayout.Same(app)) throw new InvalidDataException(Loc.Get("Actions.Stale"));
                int x = Number(nums[0], 0, 99), y = Number(nums[1], 0, 99), w = Number(nums[2], 1, 100 - x), h = Number(nums[3], 1, 100 - y);
                AddPin(null, null, app, new Rect(x * .01, y * .01, w * .01, h * .01));
            }, true)));
        live.Visibility = Visibility.Collapsed;
        source.SelectionChanged += (_, _) => { still.Visibility = Vis(source.SelectedIndex == 0); live.Visibility = Vis(source.SelectedIndex == 1); };
        ReferenceWindow? Pick() => pins.SelectedItem is PinChoice choice && _host.Pins.Contains(choice.Pin) ? choice.Pin : null;
        void ToggleGroup(bool show)
        {
            foreach (var p in _host.Pins.Where(p => p.GroupName == group.Text.Trim()).ToArray())
                if (show) { p.SetPass(false); p.Show(); } else p.Hide();
            Reload();
        }
        Add(Line(Field(L("分组名", "Group"), group), Field(L("来源", "Source"), source)), still, live,
            Heading(L("贴窗管理", "Open references")), Line(pins, Btn(L("刷新", "Refresh"), Reload),
                Btn(L("解锁", "Unlock"), () => { Pick()?.SetPass(false); Reload(); }),
                Btn(L("关闭选中", "Close selected"), () => { Pick()?.Close(); Reload(); })),
            Row(Btn(L("收起本组", "Hide group"), () => ToggleGroup(false)), Btn(L("显示本组", "Show group"), () => ToggleGroup(true)),
                Btn(L("全部显示并解锁", "Show and unlock all"), () => { foreach (var p in _host.Pins) { p.SetPass(false); p.Show(); } Reload(); })),
            Hint(L("开启穿透后，从本页或托盘解除。截图只在手动选择区域后读取，不自动保存。", "Unlock click-through here or from the tray. Region captures are not saved automatically.")));
        _activate = arg =>
        {
            Reload();
            if (arg?.Text != null)
            {
                if (arg.Text.Length > QuickCapture.MaxLength) throw new InvalidDataException(Loc.Get("Box.Large"));
                if (typed && arg.Text != text.Text && !Confirm(L("替换未保存的参考文字？","Replace unsaved reference text?"))) { DeclineInput(); return; }
                source.SelectedIndex = 0;
                if (arg.Text != text.Text) { text.Text = arg.Text; typed=false; beforeOcr=null; }
            }
            if (arg?.Picture != null) { source.SelectedIndex = 0; Load(arg.Picture); }
            if (arg?.Files?.FirstOrDefault() is string f) { source.SelectedIndex = 0; Load(new SourcePicture(f).Load()); }
        };
    }
    sealed record PinChoice(ReferenceWindow Pin, string Name) { public override string ToString() => Name; }
}
