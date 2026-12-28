using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Models;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildLife(string id)
    {
        if (id == "Home" || id == "Warranty") Inventory(id == "Warranty");
        if (id == "Split") Ledger();
        if (id == "Cards") Flashcards();
    }

    sealed record DeadlineChoice(string Key, string Label, DateTime Date)
    {
        public override string ToString()
        {
            int days=(Date.Date-DateTime.Today).Days;
            var distance=days==0?L("今天","Today"):days>0?L($"余 {days} 天",$"{days} d left"):L($"已过 {-days} 天",$"{-days} d past");
            return Date.ToString("yyyy-MM-dd") + "  ·  " + Label + "  ·  " + distance;
        }
    }
    internal static DateTime ReminderAt(DateTime deadline,int lead,string text)
    {
        if(lead is <0 or >365 || deadline.Date.Ticks < TimeSpan.TicksPerDay * lead ||
            !TimeOnly.TryParseExact(text.Trim(),["H:mm","HH:mm"],System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out var time))
            throw new InvalidDataException(L("提醒时间请填 24 小时制，例如 09:30。","Use a 24-hour time such as 09:30."));
        return deadline.Date.AddDays(-lead).Add(time.ToTimeSpan());
    }
    static DateField DateInput(string caption)
    {
        var field = new DateField { Width = 152, Margin = Gap, ToolTip = caption };
        field.RefreshLocale();
        System.Windows.Automation.AutomationProperties.SetName(field, caption);
        return field;
    }
    void Inventory(bool warranty)
    {
        var assets = _owner.Assets;
        var name = Input(L("物品", "Item"), max: 100);
        var model = Input(L("型号或标签", "Model or tag"), max: 160);
        var location = Input(L("存放位置", "Location"), max: 200);
        var person = Input(L("借给谁", "Borrower"), max: 100);
        var notes = Input(L("备注", "Details"), lines: 2, max: 4000);
        var purchase = DateInput(L("购买日", "Purchased"));
        var returns = DateInput(L("退换截止", "Return by"));
        var expires = DateInput(L("保修截止", "Warranty ends"));
        var renewal = DateInput(L("续费日期", "Renewal"));
        var loan = DateInput(L("应还日期", "Due back"));
        var days = Input(L("提前天数", "Days before"), "0", 84);
        var alarm = Input(L("提醒时间","Time"),"09:00",85,max:5);
        var counts=Hint("");
        var targets = Combo(L("选择提醒事项", "Choose date"), Array.Empty<object>());
        var file = Hint("");
        var status = Hint("");
        var find = Input(L("按物品、标签、位置或借用人查找", "Find item, tag, location or borrower"));
        var saved = List(L("物品列表", "Items"), 127);
        saved.Height = double.NaN; saved.MinHeight = 38; saved.MaxHeight = 127;
        bool lendingAgain=false;
        var activeOnly = Check(warranty ? L("30 天内到期", "Due in 30 days") : L("仅看借出", "On loan"));
        var overdueOnly=Check(warranty?L("已过期限","Past dates"):L("逾期未还","Overdue loans"));
        LifeItem? current = null;
        string? staged = null;
        string? Attachment(LifeItem? item) => warranty ? item?.Receipt : item?.Photo;
        bool filling = false;
        bool changed = false;
        _draft = () => changed;
        var history=Hint("");
        void Notice(bool resetDays=false)
        {
            var edits=current==null?[]:_host.PlanReminders(current,current);
            var stale=edits.Where(e=>e.Different).ToArray();
            var selected=targets.SelectedItem as DeadlineChoice;
            var linked=edits.FirstOrDefault(e=>current!=null && selected!=null && e.Task.Item.LifeLink==current.Key(selected.Key));
            if(resetDays)days.Text=linked==null?"0":Math.Clamp((linked.Anchor.Date-linked.Trigger.Date).Days,0,365).ToString();
            if(resetDays)alarm.Text=linked?.Trigger.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture)??"09:00";
            status.Text=linked!=null?L("事项日期","Deadline")+" · "+linked.Anchor.ToString("d")+"     "+L("当前提醒","Current reminder")+" · "+linked.BeforeDate?.ToString("g"):
                L("保存后选择日期、提前天数和提醒时间。已过日期会显示为逾期。","Save first, then choose a date, lead time and reminder time.");
            if(stale.Length>0)status.Text+=Environment.NewLine+L("提醒待核对","Reminders to review")+" · "+string.Join(" / ",stale.Select(s=>s.Title));
            status.SetResourceReference(TextBlock.ForegroundProperty,stale.Length==0?"TextSub":"Danger");
        }
        targets.SelectionChanged+=(_,_)=>Notice(true);
        void Load(LifeItem? item)
        {
            filling = true;
            current = item;lendingAgain=false;
            staged = null;
            name.Text = item?.Name ?? ""; model.Text = item?.Model ?? ""; notes.Text = item?.Notes ?? "";
            location.Text = item?.Location ?? ""; person.Text = item?.Person ?? "";
            purchase.SelectedDate = item?.Purchased; returns.SelectedDate = item?.ReturnBy;
            expires.SelectedDate = item?.Warranty; renewal.SelectedDate = item?.Renewal; loan.SelectedDate = item?.LoanBy;
            targets.ItemsSource = item?.Dates().OrderBy(d=>(d.Type=="loan")==warranty).ThenBy(d => d.When).Select(d => new DeadlineChoice(d.Type, d.Action, d.When)).ToArray();
            targets.SelectedIndex = targets.Items.Count == 0 ? -1 : 0;
            file.Text = warranty ?
                item?.Receipt != null ? L("已存票据副本", "Receipt archived") : L("可选本地图片或 PDF，随完整备份保存副本。", "Choose an image or PDF. A copy is included in full backups.") :
                item?.Photo != null ? L("已存物品照片", "Photo archived") : L("可保存一张物品照片，与保修凭证分开保管。", "Attach an item photo. The receipt is stored separately.");
            if (item?.Returned != null) file.Text += "  ·  " + L("已归还", "Returned") + " " + item.Returned.Value.ToString("d");
            history.Text=item==null?"":string.Join(Environment.NewLine,item.Loans.Take(5).Select(e=>e.Borrower+" · "+L("归还","Returned")+" "+e.Returned.ToString("g")));
            history.Visibility=Vis(!warranty && history.Text.Length>0);
            Notice(true); filling = false; changed = false;
        }
        void Refresh(LifeItem? focus)
        {
            string term = find.Text.Trim();
            filling = true;
            string[] terms=term.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            DateTime today=DateTime.Today;
            bool OnLoan(LifeItem i)=>i.Person.Length!=0 && !i.Returned.HasValue;
            bool Past(LifeItem i)=>warranty?i.Dates().Any(d=>d.Type!="loan" && d.When<today):OnLoan(i) && i.LoanBy<today;
            bool Active(LifeItem i)=>warranty?i.Dates().Any(d=>d.Type!="loan" && d.When>=today && d.When<=today.AddDays(30)):OnLoan(i);
            bool Matches(LifeItem i)
            {
                if(terms.Length==0)return true;
                var searchable=string.Join(" ",i.Name,i.Model,i.Location,i.Person,i.Notes);
                return terms.All(t=>searchable.Contains(t,StringComparison.OrdinalIgnoreCase));
            }
            var subset = assets.Value.Where(i=>Matches(i) && (overdueOnly.IsChecked!=true||Past(i)) &&
                (activeOnly.IsChecked!=true||Active(i))).ToArray();
            saved.ItemsSource = subset;
            saved.SelectedItem = focus;
            counts.Text=L($"显示 {subset.Length} / {assets.Value.Count}  ·  已过期 {subset.Count(Past)}",
                $"Showing {subset.Length} of {assets.Value.Count}  ·  {subset.Count(Past)} past due");
            filling = false;
        }
        void CheckSaved()
        {
            if (changed || current == null || !assets.Value.Contains(current)) throw new InvalidDataException(
                L("请先保存当前记录，或重新选取物品。", "Save the record or select the item again."));
        }

        void UpdateRecord(LifeItem next)
        {
            assets.Save([next, .. assets.Value.Where(i => i.Id != next.Id)]);
            Load(next); Refresh(next);
        }
        saved.SelectionChanged += (_, _) => Safe(() =>
        {
            if (filling || saved.SelectedItem is not LifeItem next) return;
            if (changed && !Confirm(L("放弃当前未保存的改动？", "Discard unsaved changes?"))) { Refresh(current); return; }
            Load(next);
        });
        foreach (var field in new[] { purchase, returns, expires, renewal, loan }) field.DatePicked += () => { if (!filling) changed = true; };
        foreach (var box in new[] { name, model, notes, location, person }) box.TextChanged += (_, _) => { if (!filling) changed = true; };
        find.TextChanged += (_, _) => Refresh(current);
        activeOnly.Click += (_, _) => { if(activeOnly.IsChecked==true)overdueOnly.IsChecked=false; Refresh(current); };
        overdueOnly.Click += (_, _) => { if(overdueOnly.IsChecked==true)activeOnly.IsChecked=false; Refresh(current); };
        _languageChanged += () => { Refresh(current); Notice(); };
        var save = WorkBtn(Loc.Get("Save"), async token =>
        {
            var prior = current;
            if (prior != null && !assets.Value.Contains(prior)) throw new InvalidDataException(Loc.Get("Actions.Stale"));
            var modelName = Required(name.Text, L("物品名称", "Item name"));
            if (warranty && purchase.SelectedDate is DateTime date && (returns.SelectedDate < date || expires.SelectedDate < date))
                throw new InvalidDataException(L("退换与保修日期不能早于购买日。", "Return and warranty dates must be after purchase."));
            if (!warranty && person.Text.Trim().Length == 0 && loan.SelectedDate.HasValue)
                throw new InvalidDataException(L("请填写借用人。", "Enter the borrower."));
            var next = (prior ?? new LifeItem()) with
            {
                Name = modelName,
                Model = model.Text.Trim(),
                Location = location.Text.Trim(),
                Person = person.Text.Trim(),
                Purchased = purchase.SelectedDate,
                ReturnBy = returns.SelectedDate,
                Warranty = expires.SelectedDate,
                Renewal = renewal.SelectedDate,
                LoanBy = loan.SelectedDate,
                Notes = notes.Text,
                Returned = !lendingAgain && person.Text.Trim() == prior?.Person && loan.SelectedDate == prior?.LoanBy ? prior?.Returned : null
            };
            var oldDates = prior?.Dates().ToList() ?? [];
            foreach (var d in oldDates)
            {
                if (!next.Dates().Any(n => n.Type == d.Type) && _host.FindReminder(prior!.Key(d.Type)) != null)
                    throw new InvalidDataException(d.Action + " · " + L("仍有关联待办，请在待办页先完成提醒后再清除日期。",
                        "Complete its linked task in Tasks before removing this date."));
            }
            if(prior is {Returned:null} && prior.Person.Length>0 && !string.Equals(next.Person,prior.Person,StringComparison.Ordinal))
                if(!Confirm(L("将更正当前借用人。若这是下一笔借出，请先取消并标记归还。","Correct the current borrower? For a new loan, cancel and mark the previous loan returned."))){Say(Loc.Get("Cancel"));return;}
            var changes=prior==null?[]:_host.PlanReminders(prior,next).Where(e=>e.Different).ToArray();
            bool sync=false;
            if(changes.Length>0)
            {
                var prompt=string.Join(Environment.NewLine+Environment.NewLine,changes.Select(e=>e.Summary));
                var choice=Choose(prompt,L("同步更新","Update both"),L("保留原提醒","Keep reminders"));
                if(choice==0){Say(Loc.Get("Cancel"));return;}
                sync=choice==1;
                var held=new Dictionary<string,DateTime>(next.Deferred);
                foreach(var edit in changes)
                {
                    var kind=edit.Task.Item.LifeLink!.Split('/')[1];
                    if(sync)held.Remove(kind);
                    else if(!held.ContainsKey(kind))held[kind]=prior!.Dates().First(x=>x.Type==kind).When;
                }
                next=next with {Deferred=held};
            }
            if (staged != null)
            {
                var archive = await Task.Run(() => LifeItem.Archive(staged, token), token);
                next = warranty ? next with { Receipt = archive } : next with { Photo = archive };
            }
            token.ThrowIfCancellationRequested();
            if (!Alive) return;
            if(changes.Any(e=>e.Stale))throw new InvalidDataException(Loc.Get("Actions.Stale"));
            var before=assets.Value;
            assets.Save([next,..before.Where(x=>x.Id!=next.Id)]);
            if(sync)
            {
                try { if(!_host.ApplyLifeSync(changes))throw new IOException(Loc.Get("Actions.Failed")); }
                catch {assets.Save(before); throw;}
            }
            Load(next);Refresh(next);
            bool heldBack=changes.Length!=0 && !sync;
            Say(heldBack?L("已保留原提醒，可在关联提醒中核对。","Original reminder kept. Review linked reminders."):Loc.Get("Actions.Saved"),heldBack);
        }, true, "SaveLife");
        var mark = Btn(L("标为已归还", "Mark returned"), () =>
        {
            CheckSaved(); var item = current!;
            if (item.Returned != null || item.Person.Length == 0) return;
            if (!Confirm(L("确认已归还并完成对应的借还提醒？", "Mark returned and finish its linked reminder?"))) return;
            UpdateRecord(item.Return(DateTime.Now));
            if (!_host.SetLifeReminder(item, "loan", null)) { UpdateRecord(item); throw new IOException(Loc.Get("Actions.Failed")); }
            Notice(); Say(Loc.Get("Actions.Saved"));
        });
        var lend=Btn(L("再次借出","Lend again"),()=>{
            CheckSaved();
            if(current!.Returned==null){Say(L("请先标为已归还。","Return the previous loan first."),true);return;}
            lendingAgain=true;person.Clear();loan.SelectedDate=null;changed=true;person.Focus();
        });
        var add = Btn(L("新增物品", "New item"), () =>
        {
            if (changed && !Confirm(L("放弃当前改动？", "Discard current edits?"))) return;
            Load(null); Refresh(null); name.Focus();
        });
        void DateAction(bool remove)
        {
            CheckSaved();
            if (targets.SelectedItem is not DeadlineChoice d) throw new InvalidDataException(L("请先填写并保存日期。", "Save a date first."));
            var trigger = remove ? (DateTime?)null : ReminderAt(d.Date, Number(days,0,365),alarm.Text);
            var link=current!.Key(d.Key);
            var existing=_host.FindReminder(link);
            if(remove && existing==null){Say(L("这项日期还没有待完成的提醒。","No open reminder for this date."));return;}
            var before=existing==null?null:new MainWindow.ReminderEdit(existing,d.Date,d.Label+" · "+current.Name,trigger??d.Date);
            string message=current.Name+" · "+d.Label+" · "+d.Date.ToString("d")+Environment.NewLine;
            if(existing!=null)message+=existing.Text+" · "+existing.DueAt?.ToString("g")+Environment.NewLine;
            message+="→ "+(trigger?.ToString("g")??L("完成该提醒","Mark the reminder done"));
            if(before?.Manual==true)message+=Environment.NewLine+L("原待办包含单独调整，请确认是否继续。","This task has custom changes. Check before continuing.");
            if(trigger<DateTime.Now)message+=Environment.NewLine+L("这个提醒时间已过去。","This time is in the past.");
            if (!Confirm(message))return;
            if(before?.Stale==true || !ReferenceEquals(existing,_host.FindReminder(link)))
                throw new InvalidDataException(Loc.Get("Actions.Stale"));
            var done = _host.SetLifeReminder(current, d.Key, trigger); Notice(true); Say(Loc.Get(done ? "Actions.Saved" : "Actions.Failed"), !done);
        }
        void Stage(string path)
        {
            LocalFiles.Validate(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp") && !(warranty && ext == ".pdf"))
                throw new InvalidDataException(L("不支持该附件格式。", "Unsupported attachment."));
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 1 or > 33554432) throw new InvalidDataException(L("文件须在 1 字节至 32 MiB 之间。", "Choose a file between 1 byte and 32 MiB."));
            if (Attachment(current) != null && !Confirm(L("保存后改用新附件，旧副本仍保留在本地。继续吗？", "Keep the old local copy and use this attachment after saving?"))) return;
            staged = path; changed = true;
            file.Text = Path.GetFileName(path) + "  ·  " + ToolFiles.Size(info.Length) + "  ·  " + L("待保存", "Unsaved");
        }
        var receipt = Btn(warranty ? L("选择凭证", "Attach receipt") : L("选择照片", "Attach photo"), () =>
        {
            var filter = warranty ? "PDF / Images|*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.webp" : "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp";
            if (PickMany(filter, false).FirstOrDefault() is string path) Stage(path);
        });
        string AttachedPath()
        {
            if (staged != null) return staged;
            CheckSaved();
            return Attachment(current) is string leaf ? LifeItem.ReceiptFile(leaf) :
                throw new InvalidDataException(L("请先选择一个附件。", "Choose an attachment first."));
        }
        Add(Line(SearchField(find), add),
            Row(activeOnly,overdueOnly,counts, Btn(L("导出物品清单", "Export inventory"), () =>
            {
                if (SavePath(ToolFiles.NewName("items", ".csv"), "CSV|*.csv") is not string path) return;
                var rows = saved.Items.Cast<LifeItem>().Select(i => new[]{i.Name,i.Model,i.Location,i.Person,
                    i.LoanBy?.ToString("yyyy-MM-dd")??"",i.Returned?.ToString("yyyy-MM-dd")??"",i.Purchased?.ToString("yyyy-MM-dd")??"",
                    i.ReturnBy?.ToString("yyyy-MM-dd")??"",i.Warranty?.ToString("yyyy-MM-dd")??"",i.Renewal?.ToString("yyyy-MM-dd")??"",i.Notes}).ToList();
                ToolFiles.Write(path, new TextTable([L("物品","Item"),L("型号","Model"),L("位置","Location"),L("借用人","Borrower"),
                    L("应还","Due"),L("归还","Returned"),L("购买日","Purchased"),L("退换截止","Return by"),L("保修截止","Warranty ends"),
                    L("续费","Renewal"),L("备注","Notes")], rows).Delimited(',', true), true); Exported(path); Say(path);
            })), saved,
            Line(Field(L("物品名", "Name"), name), Field(L("型号 / 标签", "Model / tags"), model)));
        model.Width = 193;
        if (warranty)
        {
            Add(Row(new[] { purchase, returns, expires, renewal }.Select(d => Field(d.ToolTip.ToString()!, d)).ToArray()));
        }
        else Add(Line(Field(L("存放位置", "Location"), location), Field(L("借给谁", "Borrower"), person),
            Field(L("应还日期", "Due back"), loan)));
        if (!warranty) person.Width = 128;
        Add(Field(L("备注", "Notes"), notes), file,
            Row(save, receipt, Btn(L("查看附件", "View attachment"), () =>
            {
                var path = AttachedPath();
                if (Path.GetExtension(path).ToLowerInvariant() is ".pdf" or ".webp") OpenLocation(path, true);
                else Go("Pin", new ToolInput(Files: [path]));
            }), Btn(L("显示位置", "Locate file"), () => OpenLocation(AttachedPath(), true)),
                Btn(warranty ? L("查看借还", "View loan") : L("查看保修", "View warranty"), () =>
                {
                    CheckSaved(); Go(warranty ? "Home" : "Warranty", new ToolInput(Source: current!.Id.ToString("N")));
                }), warranty ? new Border() : mark,
                Btn(L("删除记录", "Remove record"), () =>
                {
                    CheckSaved();
                    if (_host.HasActiveLifeTask(current!)) { Say(L("请先完成关联提醒。", "Finish linked reminders first."), true); return; }
                    if (!Confirm(L("删除当前物品记录？保留照片和凭证副本。", "Remove record and keep photo and receipt copies?"))) return;
                    assets.Save(assets.Value.Where(i => i.Id != current!.Id).ToList()); Load(null); Refresh(null);
                })), Heading(L("关联待办提醒", "Linked reminders")),
            targets,Row(Field(L("提前天数","Days before"),days),Field(L("时间","Time"),alarm), Btn(L("设置提醒", "Set reminder"), () => DateAction(false)),
                Btn(L("完成提醒", "Mark done"), () => DateAction(true))), status);
        if(!warranty)
        {
            Add(Row(lend,Btn(L("打印标签","Print label"),()=>{
                CheckSaved();
                var label=new[]{current!.Name,current.Model,current.Location}.Where(t=>!string.IsNullOrWhiteSpace(t)).ToArray();
                string preview=string.Join(Environment.NewLine,label);
                if(!Confirm(preview,L("选择打印机","Choose printer")))return;
                if(AppPaths.IsSandbox){Say(L("试用模式仅预览。","Preview only."));return;}
                var picker=new PrintDialog();
                if(picker.ShowDialog()!=true)return;
                var paper=new System.Windows.Documents.FlowDocument{PageWidth=picker.PrintableAreaWidth,
                    PageHeight=picker.PrintableAreaHeight,PagePadding=new Thickness(16),
                    FontFamily=new System.Windows.Media.FontFamily("Microsoft YaHei UI"),ColumnWidth=picker.PrintableAreaWidth};
                for(int i=0;i<label.Length;i++)
                    paper.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(label[i]))
                    {FontSize=i==0?22:16,FontWeight=i==0?FontWeights.Bold:FontWeights.Normal,Margin=new Thickness(0,0,0,4)});
                picker.PrintDocument(((System.Windows.Documents.IDocumentPaginatorSource)paper).DocumentPaginator,"JeffBox");
            }),Btn(L("借还流水","Loan history"),()=>
            {
                CheckSaved();
                var lines=current!.Loans.Select(x=>x.Borrower+" · "+x.Due?.ToString("d")+" → "+x.Returned.ToString("g"));
                if(!lines.Any()){Say(L("还没有借还记录。","No loan history yet."));return;}
                Confirm(string.Join(Environment.NewLine,lines),L("知道了","OK"));
            })),history);
        }
        _activate = arg =>
        {
            if (arg?.Files?.FirstOrDefault() is string attachment)
            {
                if (changed && !Confirm(L("放弃当前编辑并创建新物品？", "Discard current edits and start a new item?"))) return;
                Load(null); Refresh(null); Stage(attachment);
                name.Focus(); Say(L("填写物品名称并保存，才会复制附件。", "Name and save the item to archive this file."));
                return;
            }
            if (changed && arg?.Source == null) { Refresh(current); return; }
            if (changed && !Confirm(L("当前记录有未保存的改动，重新加载？", "Discard unsaved changes and reload?"))) return;
            var selected = arg?.Source != null ? assets.Value.FirstOrDefault(t => t.Id.ToString("N") == arg.Source) :
                assets.Value.FirstOrDefault(t => t.Id == current?.Id);
            Load(selected); Refresh(selected);
            if (arg?.Source != null && selected == null) Say(Loc.Get("Box.Missing"), true);
        };
    }
}
