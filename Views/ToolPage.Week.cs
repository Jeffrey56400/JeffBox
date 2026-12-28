using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void Capacity()
    {
        var budget = Combo(L("可用时间", "Budget"), [L("当前空档", "Current gap"), "15 min", "30 min", "60 min"], 132);
        var week = new StackPanel();
        var title = Label("", 16, true);
        var list = List(L("未排期待办", "Tasks without plans"), 148, true);
        var query = Input(L("筛选待办 · Ctrl 多选一起试排", "Filter tasks · Ctrl-select to plan together"),max:160);
        var quickFilter = SearchField(query);
        list.Height = double.NaN; list.MinHeight = 32; list.MaxHeight = 154;
        var groupTemplate=(DataTemplate)_owner.FindResource("WeekGroupLine");
        var scope = Combo(L("建议类型", "Status"), [L("现在可完成", "Fits now"), L("超期风险", "At risk"), L("可稍后安排", "Later"), L("未填时长", "No estimate"),
            L("暂无空档","No open slot"),L("全部未排期","All unplanned")], 165);
        var info = Hint(""); var detail = Hint("");
        var range = Hint("");
        var scheduled = List(L("当日计划", "Scheduled"), 120);
        int offset = 0;
        DateTime day = DateTime.Today;
        Button? commit = null, editTask=null, undoPlan=null;
        Func<bool>? undo = null;
        CapacityPlanner? plan = null;
        bool opened=false;
        bool rebuilding=false;
        TodoApp.Models.TodoItem[] snapshot=[];
        void Suggestions()
        {
            if (plan == null) return;
            var items = plan.Candidates;
            info.Text = L($"现在可做 {items.Count(t => t.Now)}  ·  风险 {items.Count(t => t.Risk)}  ·  未估时 {items.Count(t => t.Duration == 0)}",
                $"Fits now {items.Count(t => t.Now)}  ·  At risk {items.Count(t => t.Risk)}  ·  No estimate {items.Count(t => t.Duration == 0)}");
            quickFilter.Visibility=Vis(items.Length>4 || query.Text.Length>0);
            var terms=query.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            var selected=list.SelectedItems.Cast<TimeSuggestion>().Select(t=>t.Id).ToHashSet();
            var candidates=items.Where(t => (scope.SelectedIndex switch
            {
                0 => t.Now,
                1 => t.Risk,
                2 => !t.Now && !t.Risk && t.Duration > 0 && t.Start!=null,
                3 => t.Duration == 0,
                4 => t.Duration>0 && t.Start==null,
                _ => true
            }) && terms.All(s=>t.Name.Contains(s,StringComparison.OrdinalIgnoreCase))).ToArray();
            rebuilding=true;
            try
            {
                list.ItemsSource=candidates;
                foreach(var t in candidates.Where(t=>selected.Contains(t.Id)))list.SelectedItems.Add(t);
                if(list.SelectedItems.Count==0 && candidates.Length>0)list.SelectedIndex=0;
            }
            finally {rebuilding=false;}
            UpdateSelection();
            list.Visibility = Vis(list.Items.Count != 0);
            if (list.Items.Count == 0) detail.Text = L("当前没有匹配事项，可换一个筛选条件。", "No results. Try another status.");
        }
        void UpdateSelection()
        {
            bool multi=list.SelectedItems.Count>1;
            list.ItemTemplate=multi?groupTemplate:null;
            if(editTask!=null)editTask.IsEnabled=list.SelectedItems.Count==1;
            if(undoPlan!=null)undoPlan.IsEnabled=undo!=null;
            if (commit != null)
            {
                commit.IsEnabled = list.SelectedItems.Count>0 && list.SelectedItems.Cast<TimeSuggestion>().All(t=>!t.Risk && t.Start.HasValue);
                commit.Content=list.SelectedItems.Count>1?L("一起试排","Plan together"):L("预览排入","Schedule");
            }
            if (list.SelectedItem is not TimeSuggestion t) {detail.Text="";return;}
            if(list.SelectedItems.Count>1)
            {
                int total=list.SelectedItems.Cast<TimeSuggestion>().Sum(r=>r.Duration);
                detail.Text=L($"选中 {list.SelectedItems.Count} 项 · 共 {total} 分钟。按截止日和优先级寻找独立空档，可能跨天。",
                    $"{list.SelectedItems.Count} tasks · {total} min. Preview by due date and priority across available days.");
                if(commit?.IsEnabled==false)
                    detail.Text+=L(" 请先补全时长，或取消选择超期、无空档的事项。"," Add estimates or deselect tasks with a risk or no opening.");
                return;
            }
            detail.Text = t.Name + "    " + (t.Due == null ? L("无截止日", "No deadline") : L("截止 ", "Due ") + t.Due?.ToString("g")) +
                (t.Start is DateTime at ? "    " + at.ToString("M/d HH:mm") + " – " + at.AddMinutes(t.Duration).ToString("M/d HH:mm") : "");
        }
        list.SelectionChanged += (_, _) => { if(!rebuilding)UpdateSelection(); };
        void SelectDay(DayLoad entry)
        {
            day = entry.Day;
            var gaps = entry.Open.Select(s => s.Start.ToString("HH:mm") + "–" + s.End.ToString("HH:mm"));
            range.Text = entry.Day.ToString("M/d") + "    " + L("剩余连续空档", "Available blocks") + "   " +
                (entry.Open.Length == 0 ? "—" : string.Join("    ", gaps.Take(12))) +
                (entry.Overlap > 0 ? L("   重叠 ", "   Overlap ") + entry.Overlap + " min" : "") +
                (entry.Outside > 0 ? L("   时段外 ", "   Outside ") + entry.Outside + " min" : "");
            scheduled.ItemsSource = snapshot.Where(x => !x.IsDone && TaskSchedule.From(x).On(entry.Day))
                .OrderBy(t => t.PlanAt).Select(t => t.PlanAt?.ToString("M/d HH:mm") + "  ·  " + t.EstimatedMinutes + " min   " + t.Text).ToArray();
            scheduled.Visibility = Vis(scheduled.Items.Count > 0);
        }
        void Refresh()
        {
            var minutes = new[] { 0, 15, 30, 60 }[Math.Max(0, budget.SelectedIndex)];
            snapshot=_host.PlanningRows();
            plan = CapacityPlanner.Build(snapshot, _host.ToolSettings.PlanningHours, DateTime.Now, minutes, offset);
            if(!opened && !plan.Candidates.Any(r=>r.Now) && plan.Candidates.Length>0)scope.SelectedIndex=5;
            opened=true;
            Suggestions();
            week.Children.Clear();
            int total = plan.Days.Sum(x => x.Planned);
            title.Text = plan.Days.First().Day.ToString("MM/dd") + " – " + plan.Days.Last().Day.ToString("MM/dd") +
                L($"   已排 {total} 分钟 · 余 {plan.Days.Sum(d => d.Remaining)} 分钟",
                  $"   {total} min planned · {plan.Days.Sum(d => d.Remaining)} min free");
            foreach (var item in plan.Days)
            {
                var dayBtn = Btn(item.Label, () => SelectDay(item), item.Day == DateTime.Today);
                dayBtn.Width = 102; dayBtn.Tag = "CalendarDay";
                var bar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = Math.Max(1, item.Capacity),
                    Value = item.Reserved,
                    Height = 7,
                    Margin = Gap,
                    BorderThickness = new Thickness(0),
                    BorderBrush = Brushes.Transparent,
                    Template = (ControlTemplate)_owner.FindResource("WeekBar")
                };
                bar.SetResourceReference(Control.ForegroundProperty, item.Overlap + item.Outside > 0 ? "Danger" : "Accent");
                bar.SetResourceReference(Control.BackgroundProperty, "Surface2");
                var extra = (item.Outside > 0 ? L($"时段外 {item.Outside}", $"Outside {item.Outside}") : "") +
                    (item.Overlap > 0 ? L($"  重叠 {item.Overlap}", $"  Overlap {item.Overlap}") : "");
                var n = Label($"{item.Reserved} / {item.Capacity}   ·  " + L("余 ", "Free ") + item.Remaining +
                    (extra.Length == 0 ? "" : Environment.NewLine + extra.Trim()), 12, false,
                    item.Overlap + item.Outside > 0 ? "Danger" : "TextBody", Gap);
                n.Width = 168; n.TextAlignment = TextAlignment.Right; n.VerticalAlignment = VerticalAlignment.Center;
                var control = new DockPanel();
                control.Children.Add(dayBtn); DockPanel.SetDock(n, Dock.Right); control.Children.Add(n); control.Children.Add(bar);
                week.Children.Add(control);
            }
            var picked = plan.Days.FirstOrDefault(d => d.Day == day) ?? plan.Days.First();
            SelectDay(picked); Say(_host.ToolSettings.PlanningHours.Description());
        }
        budget.SelectionChanged += (_, _) => Safe(Refresh);
        scope.SelectionChanged += (_, _) => Suggestions();
        query.TextChanged += (_,_)=>Suggestions();
        void Schedule()
        {
            if(list.SelectedItems.Count>1)
            {
                var rows=list.SelectedItems.Cast<TimeSuggestion>().ToArray();
                var batch=WeekProposal.Create(_host.PlanningRows(),rows.Select(t=>t.Id),_host.ToolSettings.PlanningHours,DateTime.Now);
                if(batch.Rows.Length==0){Refresh();Say(Loc.Get("Actions.Stale"),true);return;}
                var explanation=string.Join(Environment.NewLine,batch.Rows.Select(r=>r.Name+"   ·   "+
                    (r.Start is DateTime begin ? begin.ToString("M/d HH:mm")+" – "+begin.AddMinutes(r.Duration).ToString("M/d HH:mm") : "")+
                    (r.Risk || !r.Start.HasValue?"   "+r.Reason:"")));
                if(!batch.Feasible)
                {
                    var reason=batch.SearchLimited
                        ? L("已达到试排上限，尚未找到合适的顺序。可减少所选任务再试。未改动任务。","Planning limit reached. Try fewer tasks. Nothing was changed.")
                        : L("合并试排后存在超期风险或空档不足。没有改动任务。","The combined plan would be late or has no room. Nothing was changed.");
                    Confirm(reason+
                        Environment.NewLine+explanation,L("返回调整","Review tasks"));
                    return;
                }
                if(batch.Adjusted)explanation=L("已调整顺序，为长任务留出连续空档。","Reordered to leave uninterrupted time for longer tasks.")+Environment.NewLine+explanation;
                if(!Confirm(explanation+Environment.NewLine+L("按以上时间排入全部任务，保留各自截止时间？","Schedule all at these times, keeping existing deadlines?")))return;
                var edit=_host.CommitWeek(batch,DateTime.Now);
                if(edit.Undo!=null)undo=edit.Undo;
                Refresh();Say(edit.Message,edit.Undo==null);
                return;
            }
            if (list.SelectedItem is not TimeSuggestion t || t.Risk || t.Start is not DateTime at)
                throw new System.IO.InvalidDataException(L("请选择没有超期风险的建议，或手动调整。", "Choose a feasible suggestion or edit the plan."));
            if (!Confirm(detail.Text + Environment.NewLine + L("只写入计划，保留截止时间。", "Schedule this task and keep its deadline."))) return;
            var result = _host.CommitSuggestion(t, DateTime.Now);
            if (result.Undo != null) undo = result.Undo;
            Refresh(); Say(result.Message, result.Undo == null);
        }
        commit = Btn(L("预览排入", "Schedule"), Schedule, true, "ScheduleSuggestion"); commit.IsEnabled = false;
        editTask=Btn(L("手动调整", "Edit"), () => { if (list.SelectedItems.Count==1 && list.SelectedItem is TimeSuggestion t) { _host.EditCapacity(t.Id); Refresh(); } });
        undoPlan=Btn(Loc.Get("Actions.Undo"), () =>
        {
            if (undo == null || !undo()) { Say(Loc.Get("Actions.Stale"), true); return; }
            undo = null; Refresh(); Say(Loc.Get("Actions.Undone"));
        });
        Add(Row(budget, scope, Btn(L("刷新", "Refresh"), Refresh),
            Btn(L("设置工作时段", "Work hours"), () => { _host.CapacitySettings(_owner); Refresh(); })),
            info,quickFilter,list,detail,Row(commit,editTask,undoPlan),
            Heading(L("每周容量 · 时段内占用 / 工作分钟 · 剩余空档", "Week · Reserved / work minutes · free")),
            Row(Btn("‹", () => { offset = Math.Max(-52, offset - 1); Refresh(); }), Btn(L("本周", "This week"), () => { offset = 0; day = DateTime.Today; Refresh(); }),
                Btn("›", () => { offset = Math.Min(52, offset + 1); Refresh(); })), title, week, range, scheduled,
            Hint(L("按住 Ctrl 多选一起试排。空档扣除已过时间、休息和任务间缓冲，确认后才排入。", "Ctrl-select to plan together. Openings exclude elapsed time, breaks and buffers. Confirm to schedule.")));
        _languageChanged += () => { if (_owner.ActivePage == this) Refresh(); };
        _activate = _ => Refresh();
    }
}
