using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Models;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    void Ledger()
    {
        var store = new LocalRecord<List<Bill>>("ledger", JournalContext.Default.ListBill);
        var book = Input(L("账本名", "Book"), store.Value.FirstOrDefault()?.Book ?? L("日常", "Daily"), max: 60);
        LocalizeDefault(book, () => store.Value.Count == 0 && !HasDraft);
        var books = Combo(L("已有账本", "Books"), Array.Empty<object>(), 168);
        var kind=Combo(L("类型","Type"),[L("支出","Expense"),L("退款","Refund"),L("已转账","Paid back")],118);
        var title = Input(L("费用项目", "Expense"), max: 80);
        var payer = Input(L("付款人", "Paid by"), width: 120, max: 50);
        var money = Input(L("金额", "Amount"), width: 125, max: 16);
        var memo = Input(L("备注", "Notes"), max: 200);
        var people = Input(L("参加分摊的人", "Participants"), max: 1200);
        var items = List(L("费用明细", "Entries"), 104);
        List<Bill> rows = [];
        Settlement? calculation = null;
        List<Bill>? undo = null;
        string? undoBook = null;
        string Report() => rows.Count > 0 && calculation != null ? calculation.Report(book.Text.Trim(),rows) : "";
        var balances = new StackPanel();
        var totals = new StackPanel();
        static Grid BalanceRow(string name, string paid, string share, string net, bool header = false)
        {
            var row = new Grid { Margin = new Thickness(4, 3, 12, 4) };
            string[] text = [name, paid, share, net];
            for (int i = 0; i < 4; i++)
            {
                row.ColumnDefinitions.Add(new());
                var cell = Label(text[i], header ? 12 : 13, i == 3 && !header, header ? "TextSub" : i == 3 ? "Accent" : "TextMain");
                cell.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                Grid.SetColumn(cell, i); row.Children.Add(cell);
            }
            return row;
        }
        var summary = Label("", 16, true, "Accent", new Thickness(0, 3, 0, 8));
        Guid? editing = null;
        bool changed = false;
        _draft = () => changed;
        var saveEntry = Btn(L("保存这笔", "Save entry"), ()=>{}, true, "AddBill");
        var mode = Label("",12,true,"Accent",Gap);
        var revert = Btn(Loc.Get("Actions.Undo"),()=>{},id:"UndoBill");
        saveEntry.Click+=(_,_)=>Safe(Save);
        revert.Click+=(_,_)=>Safe(() => {
            if (undo==null || !Replace() || !Confirm(L("撤销本次会话最近一次记账修改？","Undo the latest entry change in this session?"))) return;
            store.Save(undo);
            undo=null;
            Reset();
            book.Text=undoBook??book.Text;
            Display();
            Say(Loc.Get("Actions.Undone"));
        });
        void Store(List<Bill> next)
        {
            var previous=store.Value;
            store.Save(next);
            undo=previous;
            undoBook=book.Text;
        }
        void UpdateMode()
        {
            book.IsReadOnly=editing.HasValue;
            saveEntry.Content=editing.HasValue?L("更新这笔","Update entry"):L("保存这笔","Save entry");
            mode.Text=editing.HasValue?L("正在修改已有记录 · 账本已锁定","Editing existing entry · book locked"):
                L("新增记录","New entry");
        }
        kind.SelectionChanged+=(_,_)=>{if(title.Text.Length+money.Text.Length>0)changed=true;};
        foreach (var field in new[] { title, payer, money, people, memo }) field.TextChanged += (_, _) => changed = true;
        bool Replace() => !changed || Confirm(L("放弃尚未保存的费用明细？", "Discard changes to this entry?"));
        void Reset()
        {
            title.Clear(); payer.Clear(); money.Clear(); people.Clear(); memo.Clear(); changed = false;
            editing = null; kind.SelectedIndex=0; items.UnselectAll();
            UpdateMode();
        }
        void Display()
        {
            var chosen = book.Text.Trim();
            rows = store.Value.Where(x => x.Book.Equals(chosen, StringComparison.OrdinalIgnoreCase)).ToList();
            var settlement = calculation = Settlement.Compute(rows);
            balances.Children.Clear(); totals.Children.Clear();
            balances.Visibility = totals.Visibility = Vis(rows.Count > 0);
            if (rows.Count > 0)
            {
                var grid = new StackPanel();
                grid.Children.Add(BalanceRow(L("成员", "Member"), L("已付", "Paid"), L("分摊", "Share"), L("应收 / 应付", "Net"), true));
                foreach (var (who, paid) in settlement.Paid)
                {
                    var share = settlement.Share.GetValueOrDefault(who);
                    grid.Children.Add(BalanceRow(who, Bill.Money(paid), Bill.Money(share), (paid > share ? "+" : "") + Bill.Money(paid - share)));
                }
                balances.Children.Add(Sheet(grid));
                if(settlement.Transfers.Count==0) totals.Children.Add(Label(L("已结清","Settled"),14,true,"Success",Gap));
                foreach(var transfer in settlement.Transfers)
                {
                    string label = transfer.From+"  →  "+transfer.To+"    "+Bill.Money(transfer.Cents);
                    totals.Children.Add(Line(Label(label,14,true,"TextBody",new Thickness(0,5,0,6)),
                        Btn(L("填入还款","Fill repayment"),()=>{
                            if (!Replace())return;
                            Reset();
                            kind.SelectedIndex=2;
                            title.Text=L("还款","Repayment");
                            payer.Text=transfer.From;people.Text=transfer.To;
                            money.Text=Bill.Money(transfer.Cents);
                            money.Focus();money.SelectAll();money.BringIntoView();
                            Say(L("请填写实际归还金额后保存。仅记录，不转账。","Check the amount repaid and save. This records a payment only."));
                        })));
                }
            }
            summary.Text = L($"合计 {Bill.Money(settlement.Paid.Values.Sum())} · {rows.Count} 笔 · {settlement.Paid.Count} 人",
                $"Total {Bill.Money(settlement.Paid.Values.Sum())} · {rows.Count} entries · {settlement.Paid.Count} people");
            items.ItemsSource = rows;
            books.ItemsSource = store.Value.Select(x => x.Book).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            revert.IsEnabled=undo!=null;
            UpdateMode();
        }
        books.SelectionChanged += (_, _) => { if (books.SelectedItem is string name) { if (!Replace()) { books.SelectedIndex = -1; return; } Reset();book.Text = name; } };
        book.TextChanged += (_, _) => { if(!editing.HasValue)Display(); };
        _languageChanged+=Display;
        void Save()
        {
            var row = Bill.Create(book.Text, title.Text, payer.Text, money.Text, people.Text,kind.SelectedIndex) with { Memo = memo.Text.Trim() };
            List<Bill> updated;
            if (editing is Guid id)
            {
                var previous=store.Value.FirstOrDefault(x=>x.Id==id);
                if(previous==null || !previous.Book.Equals(row.Book,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.Get("Actions.Stale"));
                if (!Confirm(L("更新这笔费用？", "Update this expense?")+Environment.NewLine+previous+Environment.NewLine+"→ "+row)) return;
                updated = store.Value.Select(x => x.Id == id ? row with { Id = id, Created = x.Created } : x).ToList();
            }
            else
            {
                if (rows.Any(x=>x.Kind==row.Kind && x.Name==row.Name && x.Payer==row.Payer && x.Cents==row.Cents &&
                    x.Names==row.Names && x.Created.Date==DateTime.Today) &&
                    !Confirm(L("今天已记过同一项目、金额与分摊人。仍要再记一笔？","A matching entry exists today. Record another one?")))return;
                updated = [row, .. store.Value];
            }
            Store(updated); Reset(); Display(); Say(Loc.Get("Actions.Saved"));
        }
        Add(Line(Field(L("账本名 · 新名称单独记账", "Book name · enter a new name to start a book"), book),
                Field(L("切换账本", "Switch"), books)),
            Sheet(Stack(mode,Line(Field(L("项目名称", "Description"), title),Field(L("类型","Type"),kind)),
                Line(Field(L("付款人或收到退款的人","Payer or refund recipient"),payer),Field(L("金额","Amount"),money)),
                Field(L("参与人 · 例如 小林*2,小舒。已转账只填收款人", "Participants · e.g. Lin*2,Shu. For repayments enter one payee"), people),
                Line(Field(L("备注 · 可选", "Notes · optional"), memo), Row(saveEntry, Btn(L("清空输入", "Clear form"), () => { if (Replace()) Reset(); }))),
                Hint(L("权重默认 1，尾差优先给余数较大者。含付款人请写上姓名。只记录转账，不发起支付。", "Weights default to 1. Largest remainders receive leftover cents. Include the payer if sharing. No payments sent.")))),
            summary, balances, totals, items,
            Row(Btn(L("编辑所选", "Edit selected"), () =>
            {
                if (items.SelectedItem is not Bill b || !Replace()) return;
                editing = b.Id; title.Text = b.Name; payer.Text = b.Payer; money.Text = Bill.Money(b.Cents);kind.SelectedIndex=b.Kind;people.Text=b.Names; memo.Text = b.Memo; changed = false;
                UpdateMode();title.Focus();title.BringIntoView();
            },id:"EditBill"), Btn(L("移除此笔", "Remove"), () =>
            {
                if (items.SelectedItem is not Bill b || !Replace() || !Confirm(L("移除这笔费用？", "Remove expense?") + Environment.NewLine + b)) return;
                Store(store.Value.Where(v => v.Id != b.Id).ToList()); Reset(); Display();
            }),revert, Btn(L("复制明细", "Copy details"), () => Copy(Report())),
                Btn(L("保存 Markdown", "Save Markdown"), () =>
                {
                    var report=Report();
                    if (report.Length > 0 && SavePath(ToolFiles.NewName("bill", ".md"), "Markdown|*.md") is string path)
                    { ToolFiles.Write(path, report); Exported(path); Say(path); }
                })));
        payer.Width=double.NaN;
        var commands=Children[^1];Children.Remove(commands);Children.Insert(3,commands);
        Display();
    }

    void Flashcards()
    {
        var store = new LocalRecord<List<StudyCard>>("study", JournalContext.Default.ListStudyCard);
        var query = Input(L("搜索问题或标签", "Question or tag"));
        var all = Check(L("包含未到期", "Include future cards"));
        var mistakes=Check(L("仅看错题","Missed"));
        var limit=Input(L("每日上限","Daily limit"),_host.ToolSettings.Toolbox.CardLimit.ToString(),76);
        var count = Hint("");
        var deferred = new HashSet<Guid>();
        var daily = new ProgressBar { Height=6, Margin=Gap, Minimum=0, Maximum=1, Visibility=Visibility.Collapsed,
            Template=(ControlTemplate)_owner.FindResource("WeekBar") };
        daily.SetResourceReference(Control.ForegroundProperty,"Accent");
        daily.SetResourceReference(Control.BackgroundProperty,"Surface2");
        System.Windows.Automation.AutomationProperties.SetName(daily,L("每日复习进度","Daily study progress"));
        var cards = List(L("待复习", "Review queue"), 145);
        var question = Label("", 19, true, "TextMain", new Thickness(4, 8, 0, 12));
        var answer = Label("", 15, false, "TextBody", new Thickness(4, 0, 0, 10));
        var prompt = Input(L("问题", "Question"), lines: 2, max: 4000);
        var body = Input(L("答案", "Answer"), lines: 4, max: 64000);
        var tags = Input(L("标签", "Tags"), max: 100);
        var due = DateInput(L("复习日期", "Review date"));
        var editor = new StackPanel();
        var practice = new StackPanel();
        StudyCard? editing = null;
        _draft = () => editor.Visibility == Visibility.Visible &&
            (prompt.Text != (editing?.Question ?? "") || body.Text != (editing?.Answer ?? "") || tags.Text != (editing?.Tags ?? "") ||
             due.SelectedDate != (editing?.Due.Date ?? DateTime.Today));
        bool ReplaceDraft() => !HasDraft || Confirm(L("放弃当前卡片的修改？", "Discard changes to this card?"));
        NoteLink? linked = null;
        List<StudyCard>? undo = null;
        void Save(List<StudyCard> rows)
        {
            var prior = store.Value; store.Save(rows); undo = prior;
        }
        void Flip(bool front)
        {
            editor.Visibility = Vis(!front); practice.Visibility = Vis(front);
        }
        var rates = new WrapPanel();
        var nextCard = Btn(L("这轮稍后再看","Later this round"),()=>{},id:"DeferStudy");
        var reveal = Btn(L("翻开答案", "Reveal answer"), ()=>{},true,"ShowAnswer");
        reveal.Click+=(_,_)=>Safe(()=>
        {
            if (cards.SelectedItem is not StudyCard row) return;
            if (answer.Visibility==Visibility.Visible) { Front();return; }
            answer.Text = row.Answer;
            answer.Visibility = rates.Visibility = Visibility.Visible;
            reveal.Content=L("收起答案","Hide answer");
            if (Motion.Enabled) answer.BeginAnimation(OpacityProperty,Motion.Transition(.45,1,140));
        });
        void Front()
        {
            answer.Text = "";
            reveal.Content=L("翻开答案","Reveal answer");
            answer.Visibility = rates.Visibility = Visibility.Collapsed;
            question.Text = cards.SelectedItem is StudyCard row ? row.Question :
                query.Text.Length>0 || mistakes.IsChecked==true ? L("没有符合筛选的卡片","No cards match this filter") :
                L("暂无到期卡片", "No cards due");
            reveal.IsEnabled = cards.SelectedItem != null;
            nextCard.IsEnabled = cards.Items.Count>1;
        }
        void Refresh()
        {
            string needle = query.Text.Trim();
            var now = DateTime.Now;
            int reviewed=store.Value.Count(c=>c.LastReview?.Date==now.Date);
            int cap=_host.ToolSettings.Toolbox.CardLimit;
            var ready = store.Value.Where(c => (mistakes.IsChecked!=true || c.Mistakes>0) && (needle.Length == 0 || (c.Question + " " + c.Tags).Contains(needle, StringComparison.OrdinalIgnoreCase)) &&
                (all.IsChecked == true || c.Due <= now)).OrderBy(c => c.Due).ToArray();
            if(cap>0 && all.IsChecked!=true)
            {
                var admitted=ready.Where(c=>c.LastReview?.Date!=now.Date).Take(Math.Max(0,cap-reviewed)).Select(c=>c.Id).ToHashSet();
                ready=ready.Where(c=>c.LastReview?.Date==now.Date || admitted.Contains(c.Id)).ToArray();
            }
            if (ready.Length>0 && ready.All(c=>deferred.Contains(c.Id))) deferred.Clear();
            cards.ItemsSource = deferred.Count==0?ready:ready.OrderBy(c=>deferred.Contains(c.Id)).ToArray();
            cards.SelectedIndex = ready.Length == 0 ? -1 : 0;
            count.Text = L($"到期 {store.Value.Count(c => c.Due <= now)} · 共 {store.Value.Count} 张   ·   今日 {reviewed} 张",
                $"{store.Value.Count(c => c.Due <= now)} due · {store.Value.Count} total   ·   {reviewed} reviewed today");
            daily.Visibility=Vis(cap>0);
            daily.Maximum=Math.Max(1,cap);
            daily.Value=Math.Min(reviewed,cap);
            daily.ToolTip=count.Text;
            Front();
            if(cap>0 && ready.Length==0 && reviewed>=cap && query.Text.Length==0 && all.IsChecked!=true && mistakes.IsChecked!=true)
                question.Text=L("今天已完成设定数量，可勾选“包含未到期”继续。","Daily goal reached. Include future cards to continue.");
        }
        nextCard.Click+=(_,_)=>{
            if(cards.SelectedItem is not StudyCard c || cards.Items.Count<2)return;
            deferred.Add(c.Id);
            Refresh();
            Say(L("本轮稍后再看，复习日期没有变化。","Moved later in this round. Review date unchanged."));
        };
        _leave=Front;
        void Edit(StudyCard? card, ToolInput? source = null)
        {
            editing = card; linked = card?.Note; due.SelectedDate = card?.Due.Date ?? DateTime.Today;
            prompt.Text = card?.Question ?? "";
            body.Text = card?.Answer ?? source?.Text ?? "";
            tags.Text = card?.Tags ?? "";
            if (source?.Source is string note && int.TryParse(source.Title, out int line) && body.Text.Length > 0)
                linked = NoteLink.Create(note, line, body.Text);
            Flip(false); prompt.Focus();
        }
        void Rate(int grade)
        {
            if (answer.Visibility != Visibility.Visible || cards.SelectedItem is not StudyCard card) return;
            var updated = card.Rate(grade, DateTime.Now);
            Save(store.Value.Select(c => c.Id == card.Id ? updated : c).ToList());
            deferred.Remove(card.Id);
            Refresh();
            Say(L("下次复习", "Next review") + " · " + updated.Due.ToString("g"));
        }
        rates.Children.Add(Btn(L("忘了 · 10 分钟", "Again · 10 min"), () => Rate(0)));
        rates.Children.Add(Btn(L("模糊 · 明天", "Hard · tomorrow"), () => Rate(1)));
        rates.Children.Add(Btn(L("记得 · 延后", "Remembered"), () => Rate(2)));
        practice.Children.Add(Line(SearchField(query), Btn(L("新建卡片", "New card"), () => Edit(null), true)));
        practice.Children.Add(Row(all,mistakes,Btn(L("刷新","Refresh"),()=>{deferred.Clear();Refresh();}),limit,
            Btn(L("设每日上限 · 0 不限","Daily limit · 0 off"),()=>{
                int value=Number(limit,0,500);
                if(_owner.Persist(_host.ToolSettings.Toolbox with {CardLimit=value}))Refresh();
            })));
        mistakes.Click+=(_,_)=>Refresh();
        PreviewKeyDown+=(_,e)=>{
            if(e.IsRepeat || e.OriginalSource is TextBox || practice.Visibility!=Visibility.Visible ||
                System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.None)return;
            int key=e.Key switch{
                System.Windows.Input.Key.D1 or System.Windows.Input.Key.NumPad1=>0,
                System.Windows.Input.Key.D2 or System.Windows.Input.Key.NumPad2=>1,
                System.Windows.Input.Key.D3 or System.Windows.Input.Key.NumPad3=>2,_=>-1};
            if(key>=0 && rates.Visibility==Visibility.Visible){e.Handled=true;Safe(()=>Rate(key));}
            if(e.Key==System.Windows.Input.Key.Space && reveal.IsEnabled && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
            {e.Handled=true;reveal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        };
        practice.Children.Add(count); practice.Children.Add(daily); practice.Children.Add(cards);
        practice.Children.Add(Sheet(Stack(question, answer, Row(reveal,nextCard,Btn(L("编辑", "Edit"), () =>
        {
            if (cards.SelectedItem is StudyCard card) Edit(card);
        }), AsyncBtn(L("查看出处", "Source"), async () =>
        {
            if (cards.SelectedItem is StudyCard { Note: { } note })
            {
                var link=note.InCurrentProfile();
                LocalFiles.Validate(link.FilePath);
                if(!File.Exists(link.FilePath) || new FileInfo(link.FilePath).Length>8*1024*1024 ||
                    !string.IsNullOrEmpty(link.Quote) && !MdFileIo.ReadSmart(link.FilePath).Text.Contains(link.Quote,StringComparison.Ordinal))
                {
                    if(!Confirm(L("原文已变化或来源不可用。重新选择笔记来定位引文？","Quote changed or source unavailable. Pick another note?")))return;
                    var path=PickMany("Markdown|*.md;*.markdown;*.txt",false).FirstOrDefault();
                    if(path==null || cards.SelectedItem is not StudyCard card)return;
                    LocalFiles.Validate(path);
                    if(new FileInfo(path).Length>8*1024*1024)throw new InvalidDataException(Loc.Get("Box.Large"));
                    string raw=MdFileIo.ReadSmart(path).Text;
                    if(!raw.Contains(link.Quote,StringComparison.Ordinal))
                        throw new InvalidDataException(L("未找到对应引文，保留原链接。","Quote not found. Link unchanged."));
                    link=NoteLink.Create(path,link.Locate(raw),link.Quote);
                    Save(store.Value.Select(c=>c.Id==card.Id?c with {Note=link}:c).ToList());Refresh();
                }
                await _host.OpenToolNote(link.FilePath,link);
            }
            else Say(L("这张卡片没有笔记出处。", "No source note attached."));
        })), rates)));
        practice.Children.Add(Row(Btn(Loc.Get("Actions.Undo"), () =>
        {
            if (undo == null) return;
            store.Save(undo); undo = null; Refresh(); Say(Loc.Get("Actions.Undone"));
        }), Btn(L("删除卡片", "Delete card"), () =>
        {
            if (cards.SelectedItem is not StudyCard c || !Confirm(L("删除这张卡片？", "Delete this card?"))) return;
            Save(store.Value.Where(x => x.Id != c.Id).ToList()); Refresh();
        })));
        editor.Children.Add(Field(L("正面 · 问题", "Front · question"), prompt));
        editor.Children.Add(Field(L("背面 · 答案", "Back · answer"), body));
        editor.Children.Add(Line(Field(L("标签", "Tags"), tags), Field(L("复习日期", "Review date"), due)));
        editor.Children.Add(Row(Btn(Loc.Get("Save"), () =>
        {
            var when = due.SelectedDate ?? DateTime.Today;
            if (when.Date == editing?.Due.Date) when = editing.Due;
            var item = new StudyCard(editing?.Id ?? Guid.NewGuid(), Required(prompt.Text, L("问题", "Question")),
                Required(body.Text, L("答案", "Answer")), tags.Text.Trim(), when,
                editing?.Days ?? 0, editing?.Reviews ?? 0, linked){LastReview=editing?.LastReview,Mistakes=editing?.Mistakes??0};
            if(store.Value.Any(c=>c.Id!=item.Id && c.Question.Trim().Equals(item.Question.Trim(),StringComparison.OrdinalIgnoreCase)) &&
                !Confirm(L("已有同名问题，仍要保存这张卡片？","A card already has this question. Save another copy?")))return;
            Save([item, .. store.Value.Where(c => c.Id != item.Id)]);
            Flip(true); Refresh(); Say(Loc.Get("Actions.Saved"));
        }, true), Btn(Loc.Get("Cancel"), () => { if (ReplaceDraft()) Flip(true); })));
        cards.SelectionChanged += (_, _) => Front(); query.TextChanged += (_, _) => Refresh(); all.Click += (_, _) => Refresh();
        practice.Children.Add(Hint(L("空格翻面 · 1 忘了 · 2 模糊 · 3 记得。每日上限按不同卡片计，勾选未到期可主动复习全部。","Space to reveal · 1 Again · 2 Hard · 3 Good. Daily limits count unique cards. Include future to review all.")));
        Add(practice, editor); Flip(true);
        _activate = arg => {
            Refresh(); if(arg==null)return;
            if(arg.Text?.Length>body.MaxLength)throw new InvalidDataException(Loc.Get("Box.Large"));
            if(!ReplaceDraft()){DeclineInput();return;}
            if(Guid.TryParseExact(arg.Source,"N",out var id))
            {
                all.IsChecked=true;mistakes.IsChecked=false;query.Clear();Flip(true);Refresh();
                var found=store.Value.FirstOrDefault(c=>c.Id==id);
                if(found==null){Say(Loc.Get("Box.Missing"),true);return;}
                cards.SelectedItem=found;cards.ScrollIntoView(found);
            }
            else Edit(null,arg);
        };
    }
}
