using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

/// <summary>
/// 树形待办 ViewModel：子任务与父任务是同一个类型，可无限嵌套。
/// Level/Parent 用于缩进与层级面包屑；数据变更通过 PropertyChanged + Mutated 冒泡通知窗口保存。
/// 不再直接解码图片，图片解码与缓存由视图层 TodoPreviewLoader 按需异步完成。
/// </summary>
public partial class TodoViewModel : INotifyPropertyChanged
{
    [GeneratedRegex(@"!\[")]
    private static partial Regex ImageRef();

    [GeneratedRegex(@"!\[[^\]]*\]\(([^)\s]+)\)")]
    private static partial Regex FirstImageRef();

    [GeneratedRegex(@"^!\[[^\]]*\]\([^)\s]+\)\s*$", RegexOptions.Multiline)]
    private static partial Regex ImageLineRef();

    public TodoItem Item { get; }
    public TodoViewModel? Parent { get; }
    public int Level { get; }

    public Guid Id => Item.Id;

    public ObservableCollection<TodoViewModel> Children { get; }

    readonly HashSet<TodoViewModel> _hookedChildren = new();

    /// <summary>结构性变化（增删子级等）需要保存时触发</summary>
    public event Action? Mutated;

    public TodoViewModel(TodoItem item, TodoViewModel? parent = null, int level = 0)
    {
        Item = item;
        Parent = parent;
        Level = level;
        Children = new ObservableCollection<TodoViewModel>(
            item.Children.Select(c => new TodoViewModel(c, this, level + 1)));
        foreach (var c in Children) HookChild(c);
        Children.CollectionChanged += Children_CollectionChanged;
    }

    // ---------- 子级管理 ----------

    public TodoViewModel AddChild(TodoItem item)
    {
        var child = new TodoViewModel(item, this, Level + 1);
        Children.Add(child);
        return child;
    }

    void Children_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var old in _hookedChildren.ToList())
                UnhookChild(old);
            foreach (var c in Children)
                HookChild(c);
        }
        else if (e.Action != NotifyCollectionChangedAction.Move)
        {
            if (e.OldItems != null)
                foreach (TodoViewModel c in e.OldItems) UnhookChild(c);
            if (e.NewItems != null)
                foreach (TodoViewModel c in e.NewItems) HookChild(c);
        }
        // 关键：把 VM 树同步回数据模型，否则保存/重启后子任务丢失或复活
        Item.Children = Children.Select(c => c.Item).ToList();
        OnPropertyChanged(nameof(HasSubs));
        OnPropertyChanged(nameof(SubProgress));
        OnPropertyChanged(nameof(PreviewMeta));
        OnPropertyChanged(nameof(ChevronTip));
        Mutated?.Invoke();
    }

    void HookChild(TodoViewModel child)
    {
        if (_hookedChildren.Add(child))
            child.PropertyChanged += Child_PropertyChanged;
    }

    void UnhookChild(TodoViewModel child)
    {
        if (_hookedChildren.Remove(child))
            child.PropertyChanged -= Child_PropertyChanged;
    }

    void Child_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsDone))
        {
            OnPropertyChanged(nameof(SubProgress));
            OnPropertyChanged(nameof(PreviewMeta));
            Mutated?.Invoke();
        }
    }

    /// <summary>深度优先遍历自身与全部后代</summary>
    public IEnumerable<TodoViewModel> Flatten()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.Flatten())
                yield return d;
    }

    /// <summary>筛选时树内任一节点命中即显示该根</summary>
    public bool TreeMatches(Func<TodoViewModel, bool> predicate) =>
        predicate(this) || Children.Any(c => c.TreeMatches(predicate));

    /// <summary>面包屑：「父任务 › 子任务」链（不含自身）</summary>
    public string Breadcrumb
    {
        get
        {
            if (Parent == null) return "";
            var chain = new List<string>();
            for (var p = Parent; p != null; p = p.Parent)
                chain.Add(p.Text.Length > 12 ? p.Text[..12] + "…" : p.Text);
            chain.Reverse();
            return string.Join(" › ", chain);
        }
    }

    // ---------- 数据属性 ----------

    public string Text
    {
        get => Item.Text;
        set
        {
            var v = value?.Trim() ?? "";
            if (v.Length == 0)
            {
                // 不允许置空标题，但通知 UI 恢复为原值（同步触发供单测，异步回写供 LostFocus Binding）
                OnPropertyChanged();
                SynchronizationContext.Current?.Post(_ => OnPropertyChanged(nameof(Text)), null);
                return;
            }
            if (Item.Text == v)
            {
                if (value != v)
                {
                    OnPropertyChanged();
                    SynchronizationContext.Current?.Post(_ => OnPropertyChanged(nameof(Text)), null);
                }
                return;
            }
            Item.Text = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PreviewMeta));
        }
    }

    public string Details
    {
        get => Item.Details ?? "";
        set
        {
            if (Item.Details != value)
            {
                Item.Details = value;
                _firstImageParsed = false;
                _firstImageName = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PreviewDetails));
                OnPropertyChanged(nameof(PreviewMeta));
                OnPropertyChanged(nameof(FirstImageName));
            }
        }
    }

    /// <summary>详情中第一张附件文件名（仅解析名称，图片解码交给视图层按需异步执行）</summary>
    string? _firstImageName;
    bool _firstImageParsed;

    public string? FirstImageName
    {
        get
        {
            if (!_firstImageParsed)
            {
                var m = FirstImageRef().Match(Item.Details ?? "");
                _firstImageName = m.Success ? m.Groups[1].Value : null;
                _firstImageParsed = true;
            }
            return _firstImageName;
        }
    }

    public bool IsDone
    {
        get => Item.IsDone;
        set
        {
            if (Item.IsDone == value) return;
            Item.IsDone = value;
            Item.SnoozedUntil = null;
            Item.CompletedAt = value ? DateTime.Now : null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOverdue));
            OnPropertyChanged(nameof(CompletedAt));
            OnPropertyChanged(nameof(CompletedText));
            OnPropertyChanged(nameof(PreviewMeta));
        }
    }

    public DateTime? CompletedAt => Item.CompletedAt;

    public string CompletedText => Item.CompletedAt is DateTime c
        ? (Loc.Lang == "en"
            ? (c.Kind == DateTimeKind.Utc ? c.ToLocalTime() : c).ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : (c.Kind == DateTimeKind.Utc ? c.ToLocalTime() : c).ToString("M月d日 HH:mm", ZhCulture))
        : "";

    public string TextInitials => Item.GetCachedSearchInitials().PinyinInitials;

    public int Priority
    {
        get => Item.Priority;
        set { if (Item.Priority != value) { Item.Priority = value; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewMeta)); } }
    }

    public DateTime? DueAt
    {
        get => Item.DueAt;
        set
        {
            var normalized = TodoItem.NormalizeWallClock(value);
            if (Item.DueAt != normalized)
            {
                var prevDate = Item.DueAt?.Date;
                Item.DueAt = normalized;
                Item.SnoozedUntil = null;
                bool dateChanged = normalized != null && prevDate != normalized.Value.Date;
                TodoQuery.SyncMonthlyAnchorDay(Item, forceFromDue: dateChanged);
                OnPropertyChanged();
                OnPropertyChanged(nameof(DueText));
                OnPropertyChanged(nameof(IsOverdue));
                OnPropertyChanged(nameof(PreviewMeta));
            }
        }
    }

    internal void Snooze(DateTime until)
    {
        Item.SnoozedUntil = until;
        OnPropertyChanged(nameof(PreviewMeta));
    }

    public bool Remind
    {
        get => Item.Remind;
        set { if (Item.Remind != value) { Item.Remind = value; Item.SnoozedUntil = null; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewMeta)); } }
    }

    public int RemindAdvanceMinutes
    {
        get => Item.RemindAdvanceMinutes;
        set
        {
            var clamped = Math.Max(0, value);
            if (Item.RemindAdvanceMinutes != clamped)
            {
                Item.RemindAdvanceMinutes = clamped;
                Item.SnoozedUntil = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PreviewMeta));
            }
        }
    }

    public TodoRecurrence Recurrence
    {
        get => Item.Recurrence;
        set
        {
            if (Item.Recurrence != value)
            {
                Item.Recurrence = value;
                TodoQuery.SyncMonthlyAnchorDay(Item);
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasRecurrence));
                OnPropertyChanged(nameof(RecurrenceText));
                OnPropertyChanged(nameof(PreviewMeta));
            }
        }
    }

    public bool HasRecurrence => Item.Recurrence != TodoRecurrence.None;

    public string RecurrenceText => TodoQuery.RecurrenceLabel(Item.Recurrence);

    // ---------- 派生文案 ----------

    public bool HasSubs => Children.Count > 0;
    public int SubDone => Children.Count(c => c.IsDone);
    public string SubProgress => HasSubs ? Loc.F("SubProgressFmt", SubDone, Children.Count) : "";

    // 默认展开：子任务创建/加载后立即可见，可手动收起并持久化到 TodoItem.IsCollapsed
    public bool IsExpanded
    {
        get => !Item.IsCollapsed;
        set
        {
            var collapsed = !value;
            if (Item.IsCollapsed != collapsed)
            {
                Item.IsCollapsed = collapsed;
                OnPropertyChanged();
            }
        }
    }

    // 日期时间显示一律显式指定区域：中文用 zh-CN、英文用 InvariantCulture，不随系统区域出现本地化分隔符/数字
    static readonly System.Globalization.CultureInfo ZhCulture = new("zh-CN");
    static System.Globalization.CultureInfo DisplayCulture =>
        Loc.Lang == "en" ? System.Globalization.CultureInfo.InvariantCulture : ZhCulture;

    public string PlanText => Item.PlanAt is DateTime planned
        ? Loc.F("P.Slot",planned.ToString("MM/dd HH:mm"),Item.EstimatedMinutes)
        : Item.EstimatedMinutes == 0 ? "" : Loc.F("P.Estimate",Item.EstimatedMinutes);

    internal void RefreshPlan() => OnPropertyChanged(nameof(PlanText));

    public string DueText
    {
        get
        {
            if (Item.DueAt is not { } d) return "";
            if (d.Date == DateTime.Today) return Loc.F("DueTodayFmt", d.ToString("HH:mm", DisplayCulture));
            if (d.Date == DateTime.Today.AddDays(1)) return Loc.F("DueTomorrowFmt", d.ToString("HH:mm", DisplayCulture));
            return Loc.Lang == "en"
                ? d.ToString("MMM d HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                : d.ToString("M月d日 HH:mm", ZhCulture);
        }
    }

    public bool IsOverdue => !IsDone && Item.DueAt is { } d && d < DateTime.Now;

    string _dueTextSnapshot = "";
    bool _overdueSnapshot;

    /// <summary>定时刷新当前节点相对文案（跨零点、到点变红）——仅刷新自身，避免与外部 Flatten 叠成 O(N²)</summary>
    public void RefreshDue()
    {
        if (_dueTextSnapshot != DueText) { _dueTextSnapshot = DueText; OnPropertyChanged(nameof(DueText)); }
        if (_overdueSnapshot != IsOverdue) { _overdueSnapshot = IsOverdue; OnPropertyChanged(nameof(IsOverdue)); }
    }

    /// <summary>语言切换后刷新本地化派生文案——保留图片缓存不清理</summary>
    public void RefreshLocale()
    {
        foreach (var vm in Flatten())
        {
            vm._dueTextSnapshot = "";
            vm.OnPropertyChanged(nameof(DueText));
            vm.RefreshPlan();
            vm.OnPropertyChanged(nameof(SubProgress));
            vm.OnPropertyChanged(nameof(PreviewDetails));
            vm.OnPropertyChanged(nameof(PreviewMeta));
            vm.OnPropertyChanged(nameof(ChevronTip));
            vm.OnPropertyChanged(nameof(RecurrenceText));
            vm.OnPropertyChanged(nameof(CreatedText));
            vm.OnPropertyChanged(nameof(CompletedText));
        }
    }

    public string PreviewDetails
    {
        get
        {
            // 摘要里去掉图片语法（图片由悬停预览单独显示）和多余空行
            var text = ImageLineRef().Replace(Details ?? "", "");
            text = Regex.Replace(text, @"\n{2,}", "\n").Trim();
            return text.Length == 0 ? Loc.Get("NoDetails") : text;
        }
    }

    public string PreviewMeta
    {
        get
        {
            var parts = new List<string>();
            if (Priority > 0) parts.Add(Loc.F("MetaPriorityFmt", Loc.PriorityName(Priority)));
            if (Item.DueAt is { }) parts.Add(Loc.F("MetaDueFmt", DueText));
            if (HasRecurrence) parts.Add(RecurrenceText);
            if (HasSubs) parts.Add(SubProgress);
            if (Remind)
            {
                parts.Add(RemindAdvanceMinutes > 0
                    ? $"{Loc.Get("MetaRemindOn")} ({TodoQuery.RemindAdvanceLabel(RemindAdvanceMinutes)})"
                    : Loc.Get("MetaRemindOn"));
            }
            var imgs = ImageRef().Matches(Details).Count;
            if (imgs > 0) parts.Add(Loc.F("MetaImagesFmt", imgs));
            if (!IsDone && Item.SnoozedUntil is DateTime until)
                parts.Add(Loc.F("Todo.SnoozedUntil", until.ToString("MM-dd HH:mm")));
            if (IsDone && !string.IsNullOrEmpty(CompletedText))
                parts.Add(Loc.F("Todo.CompletedAtFmt", CompletedText));
            parts.Add(Loc.F("MetaCreatedFmt", CreatedText));
            return string.Join(" · ", parts);
        }
    }

    public string CreatedText => Loc.Lang == "en"
        ? Item.CreatedAt.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : Item.CreatedAt.ToString("M月d日 HH:mm", ZhCulture);

    public string ChevronTip => HasSubs ? Loc.Get("ChevronTipSubs") : Loc.Get("ChevronTipDetail");

    public event PropertyChangedEventHandler? PropertyChanged;

    void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
