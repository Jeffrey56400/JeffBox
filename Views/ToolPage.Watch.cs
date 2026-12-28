using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    sealed record RunningChoice(int Id, string Name, long Started)
    {
        public override string ToString() => Id == 0 ? ToolLabels.Translate(Name) : Name + "  ·  PID " + Id;
    }

    partial void BuildWatch(string id)
    {
        if (id != "Watch") return;
        var job = Input(L("任务名称", "Label"), max: 100);
        var output = Input(L("输出文件", "Output file"));
        var pattern=Input(L("预期文件名", "Expected names"),max:260);
        var marker = Input(L("完成标记文件", "Completion marker"));
        var time = Input(L("时间上限（分钟）", "Timeout (minutes)"), "120", 112);
        var processOnly = new RunningChoice(0, L("只观察输出", "Output only"), 0);
        var process = Combo(L("已有进程", "Running process"), [processOnly]);
        var notice = Check(L("结束时通知", "Notify"), true);
        var power = Check(L("等待期间防自动休眠", "Keep awake while waiting"));
        var list = List(L("观察中的任务", "Monitored jobs"), 117);
        list.Height=double.NaN;list.MinHeight=46;list.MaxHeight=117;
        list.ItemTemplate = (DataTemplate)_owner.FindResource("WatchLine");
        list.ItemsSource = _host.Observers;
        ToolInput? launch = null;
        var launching = Hint("");
        void RefreshProcessList()
        {
            var choices = new List<RunningChoice>();
            using var current = Process.GetCurrentProcess();
            foreach (var item in Process.GetProcesses())
            {
                using (item)
                    try
                    {
                        if (item.SessionId == current.SessionId && item.Id != current.Id && !item.HasExited)
                            choices.Add(new(item.Id, item.ProcessName, item.StartTime.ToUniversalTime().Ticks));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
            process.ItemsSource = choices.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Prepend(processOnly).ToArray();
            process.SelectedIndex = 0;
        }
        string? FileName(TextBox input) => string.IsNullOrWhiteSpace(input.Text) ? null : ToolFiles.LocalPath(input.Text.Trim());
        void Choose(TextBox field)
        {
            var dlg = new OpenFileDialog { CheckFileExists = false, CheckPathExists = true, Title = field.ToolTip.ToString()! };
            if (dlg.ShowDialog(_owner) == true) field.Text = dlg.FileName;
        }
        var chooseProcess = Line(process, Btn(L("列出进程", "List processes"), RefreshProcessList));
        var launchPanel = Line(launching, Btn(Loc.Get("Cancel"), () => { launch = null; launching.Text = ""; chooseProcess.Visibility = Visibility.Visible; ((FrameworkElement)launching.Parent).Visibility = Visibility.Collapsed; }));
        launchPanel.Visibility = Visibility.Collapsed;
        var start = WorkBtn(L("开始观察", "Start watching"), async token =>
        {
            var selected = process.SelectedItem as RunningChoice ?? processOnly;
            string? file = FileName(output);
            if (selected.Id == 0 && launch == null && file == null) throw new InvalidDataException(L("指定输出文件，或选择一个进程。", "Choose an output file or process."));
            int minutes = Number(time, 1, 1440);
            var target = new WatchTarget(job.Text.Trim().Length != 0 ? job.Text.Trim() : launch?.Title ?? (file != null ? Path.GetFileName(file) : selected.Name),
                file, FileName(marker), TimeSpan.FromMinutes(minutes), power.IsChecked == true, notice.IsChecked == true,pattern.Text.Trim());
            var baseline = await Task.Run(target.Snapshot, token);
            token.ThrowIfCancellationRequested();
            Process? handle = null;
            if (launch != null)
            {
                var hint = _host.LaunchPreview(launch.Text!, launch.Title!) ?? throw new InvalidDataException(Loc.Get("Actions.Stale"));
                if (!Confirm(launch.Title + Environment.NewLine + hint, Loc.Get("Kit.ToolLaunch"))) { Say(Loc.Get("Cancel")); return; }
                handle = await _host.LaunchForMonitor(launch.Text!, launch.Title!);
                launch = null; launchPanel.Visibility = Visibility.Collapsed; chooseProcess.Visibility = Visibility.Visible;
            }
            else if (selected.Id != 0)
            {
                handle = Process.GetProcessById(selected.Id);
                try
                {
                    if (handle.StartTime.ToUniversalTime().Ticks != selected.Started) throw new InvalidDataException(Loc.Get("Actions.Stale"));
                }
                catch { handle.Dispose(); throw; }
            }
            if (token.IsCancellationRequested || !Alive) { handle?.Dispose(); return; }
            var watch = _host.StartObservation(target, baseline, handle);
            list.SelectedItem = watch; list.ScrollIntoView(watch);
            Say(L("关闭工具箱后仍会继续观察，退出 JeffBox 时停止。", "Monitoring continues until JeffBox exits or you stop the watcher."));
        }, true, "WatchStart");
        OutputWatcher Chosen() => list.SelectedItem as OutputWatcher ?? throw new InvalidDataException(L("请选择任务", "Select a job"));
        var conditions=Hint("");
        void SelectionStatus()
        {
            if(list.SelectedItem is not OutputWatcher w){conditions.Text="";conditions.ToolTip=null;return;}
            var t=w.Target;
            var target=string.IsNullOrEmpty(t.Output)?L("进程退出","Process exit"):Path.GetFileName(Path.TrimEndingDirectorySeparator(t.Output));
            conditions.Text=target+(string.IsNullOrWhiteSpace(t.Pattern)?"":"   ·   "+t.Pattern)+
                (w.Active ? L("   ·   剩余 ","   ·   Left ")+w.Remaining : L($"   ·   {w.Outputs.Length} 项输出",$"   ·   {w.Outputs.Length} outputs"));
            conditions.ToolTip=string.Join(Environment.NewLine,
                new[]{t.Output,t.Pattern,t.Marker}.Where(s=>!string.IsNullOrEmpty(s)).Concat(w.Outputs.Take(12)));
        }
        var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => { foreach (var w in _host.Observers.Where(x => x.Active)) w.Tick(); SelectionStatus(); if (!_host.Observers.Any(x => x.Active)) tick.Stop(); };
        void Clock() { if (IsVisible && _host.Observers.Any(w => w.Active)) tick.Start(); else tick.Stop(); }
        var monitor=new StackPanel{Visibility=Vis(list.Items.Count>0)};
        void Changed(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e){Clock();monitor.Visibility=Vis(_host.Observers.Count>0);}
        _host.Observers.CollectionChanged += Changed;
        IsVisibleChanged += (_, _) => Clock();
        _dispose.Add(() => { tick.Stop(); _host.Observers.CollectionChanged -= Changed; });
        _leave = tick.Stop;
        Add(monitor,Sheet(Stack(Line(Field(L("名称 · 可选", "Label · optional"), job), Field(L("最长等待 / 分钟", "Timeout / min"), time)),
            chooseProcess, launchPanel, Field(L("输出文件或目录 · 仅观察本层新增或发生变化的文件", "Output · new or changed files in the selected folder, no subfolders"),
                Line(PathPresenter.Wrap(output), Btn(L("文件", "File"), () => Choose(output)), Btn(L("目录", "Folder"), () => { if (Folder() is string dir) output.Text = dir; }))),
            Field(L("目录内的预期文件 · 如 *.mp4;封面.jpg，每项都需满足","Folder name filters · e.g. *.mp4;cover.jpg, all required"),pattern),
            Field(L("额外完成标记文件 · 可选，如 job.done", "Optional new completion marker, e.g. job.done"),
                Line(PathPresenter.Wrap(marker), Btn(L("浏览", "Browse"), () => Choose(marker)))), Row(notice, power, start))),
            Hint(L("未指定文件或缺少完成标记时仅提示核对。标记需要晚于产物。观察日志请填 *.log。停止观察不会结束原进程。",
                "Specify the files and write a marker after them for verified completion. Use *.log to watch logs. Stopping keeps the job running.")));
        var mute=Check(L("暂停所选通知","Mute selected"));
        mute.Click+=(_,_)=>Safe(()=>{Chosen().Muted=mute.IsChecked==true;});
        list.SelectionChanged+=(_,_)=>{mute.IsChecked=(list.SelectedItem as OutputWatcher)?.Muted==true;SelectionStatus();};
        var ongoing=Stack(Heading(L("本次运行","This session")),list,conditions,Row(mute,
            Btn(L("复用条件","Reuse rules"),()=>
            {
                var t=Chosen().Target;
                if(!Confirm(L("替换下方观察条件？不会重开进程或自动开始观察。","Replace the watch rules below? No process will be started or observed automatically.")))return;
                launch=null;
                process.SelectedIndex=0;launchPanel.Visibility=Visibility.Collapsed;chooseProcess.Visibility=Visibility.Visible;
                job.Text=t.Name; output.Text=t.Output??"";marker.Text=t.Marker??"";pattern.Text=t.Pattern;
                time.Text=Math.Clamp((int)Math.Ceiling(t.Timeout.TotalMinutes),1,1440).ToString();
                notice.IsChecked=t.Notify;power.IsChecked=false;
                output.BringIntoView();
                Say(L("条件已载入。请核对本次输出和标记，再按开始观察。","Review the output and marker before starting the new watch."));
            }),Btn(L("快看产物","Preview output"),()=>{
                var files=Chosen().Outputs;
                if (files.Length==0)throw new InvalidDataException(L("尚无稳定输出。","No stable outputs yet."));
                Go("Peek",new ToolInput(Files:files));
            }),
            Btn(L("交付检查","Verify delivery"),()=>{
                var watch=Chosen();
                var folder=watch.Outputs.FirstOrDefault() is string f?Path.GetDirectoryName(f):null;
                if(folder==null)throw new InvalidDataException(L("请先等待输出。","Wait for output."));
                if(Confirm(L("将所选任务的输出目录交给交付检查？仅预选本次产物。","Inspect the output directory and preselect this batch?")))
                    Go("Deliver",new ToolInput(Files:watch.Outputs,Source:"observed"));
            })),
            Row(Btn(L("停止观察", "Stop watching"), () => Chosen().Stop()),
                Btn(L("显示输出位置", "Show output"), () => { if (Chosen().Target.Output is string path) OpenLocation(Directory.Exists(path) || File.Exists(path) ? path : Path.GetDirectoryName(path)!, File.Exists(path)); }),
                Btn(L("文件放入收件箱", "Add output to inbox"), () =>
                {
                    var files = Chosen().Outputs;
                    if (files.Length == 0 || files.Any(p => !File.Exists(p))) throw new InvalidDataException(L("尚未找到稳定、可核对的输出。", "No stable outputs available yet."));
                    if (files.Length > 40) throw new InvalidDataException(L("输出超过 40 项，请打开所在目录后分批加入。", "Over 40 outputs. Open the folder to add smaller batches."));
                    if (files.Length > 1 && !Confirm(L("将下列输出引用加入收件箱？", "Add these output references to the inbox?") + Environment.NewLine +
                        string.Join(Environment.NewLine, files.Select(p => Path.GetFileName(p))))) return;
                    CopyToInbox(files.Select(InboxClip.Reference).ToArray());
                })));
        monitor.Children.Add(ongoing);
        _activate = arg =>
        {
            if (arg is { Source: "shortcut" })
            {
                launch = arg; job.Text = arg.Title ?? "";
                launching.Text = L("等待确认启动 · ", "Ready to launch · ") + arg.Title;
                process.SelectedIndex = 0; chooseProcess.Visibility = Visibility.Collapsed; launchPanel.Visibility = Visibility.Visible;
            }
            if (arg?.Files?.FirstOrDefault() is string f)
            {
                if(arg.Source!="shortcut")
                {
                    launch=null;job.Clear();process.SelectedIndex=0;
                    chooseProcess.Visibility=Visibility.Visible;launchPanel.Visibility=Visibility.Collapsed;
                }
                marker.Clear();pattern.Clear();power.IsChecked=false;output.Text=f;
            }
            if(arg?.Source=="watch")list.SelectedItem=_host.Observers.FirstOrDefault(w=>w.Id.ToString("N")==arg.Title);
            if(list.SelectedIndex<0 && list.Items.Count>0)list.SelectedIndex=0;
            SelectionStatus();Clock();
        };
    }
}
