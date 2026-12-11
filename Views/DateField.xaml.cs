using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp.Services;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;
using Application = System.Windows.Application;

namespace TodoApp.Views;

/// <summary>
/// 现代化日期选择：字段按钮 + 应用内自绘日历下拉（今天/明天/一周后快捷 + 清除 + 年/月九宫格快跳）。
/// 完全替代框架 DatePicker——不受其样式解析与 UIA Peer 竞态影响。
/// 日期与时钟解耦：这里只管日期，时间由旁边的小时/分钟组合框负责。
/// </summary>
public partial class DateField : UserControl
{
    public static readonly DependencyProperty SelectedDateProperty =
        DependencyProperty.Register(nameof(SelectedDate), typeof(DateTime?), typeof(DateField),
            new PropertyMetadata(null, OnSelectedDateChanged, CoerceSelectedDate));

    static object? CoerceSelectedDate(DependencyObject d, object? baseValue) =>
        baseValue is DateTime dt ? TodoApp.Models.TodoItem.NormalizeWallClock(dt).Date : null;

    /// <summary>选中的日期（日期部分；时间由宿主的小时/分钟组合框负责）</summary>
    public DateTime? SelectedDate
    {
        get => (DateTime?)GetValue(SelectedDateProperty);
        set => SetValue(SelectedDateProperty, value);
    }

    /// <summary>用户挑了日期（或清除）后触发；宿主负责提交业务</summary>
    public event Action? DatePicked;

    /// <summary>明确的日期变更通知（携带新值，清除时参数为 null）</summary>
    public event Action<DateTime?>? DateCommitted;

    enum PickerMode { Days, Months, Years }

    DateTime _month = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    PickerMode _mode = PickerMode.Days;
    int _yearStart = ClampYearStart((DateTime.Now.Year / 9) * 9);
    bool _suppressNotify;

    public DateField()
    {
        InitializeComponent();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        RebuildAll();
    }

    /// <summary>宿主把焦点给字段按钮（替代原 DatePicker.Focus 的调用点）</summary>
    public void FocusField() => Field.Focus();

    /// <summary>清空已选日期并触发 DatePicked / DateCommitted(null)</summary>
    public void Clear()
    {
        CalPopup.IsOpen = false;
        if (SelectedDate != null)
            SelectedDate = null; // 经 OnSelectedDateChanged 触发刷新与清除事件
        else
            NotifyDateCommitted(null);
    }

    public void RefreshLocale()
    {
        RebuildAll();
        if (CalPopup.IsOpen) BuildView();
    }

    static void OnSelectedDateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var df = (DateField)d;
        df.RefreshText();
        // 外部直接把 SelectedDate 设为 null（如详情浮层「无期限」）时，同样通知宿主提交清除
        if (!df._suppressNotify && e.OldValue != null && e.NewValue == null)
            df.NotifyDateCommitted(null);
    }

    void NotifyDateCommitted(DateTime? date)
    {
        DatePicked?.Invoke();
        DateCommitted?.Invoke(date);
    }

    void RebuildAll()
    {
        BuildQuickRow();
        BuildWeekHeader();
        RefreshText();
        System.Windows.Automation.AutomationProperties.SetName(Field, Loc.Get("Controls.DateFieldName"));
        System.Windows.Automation.AutomationProperties.SetName(PrevBtn, Loc.Get("Controls.DatePrevName"));
        System.Windows.Automation.AutomationProperties.SetName(NextBtn, Loc.Get("Controls.DateNextName"));
    }

    void RefreshText()
    {
        if (ValueText == null) return;
        if (SelectedDate is DateTime d)
        {
            ValueText.Text = Loc.Lang == "en"
                ? d.ToString("ddd, MMM d", System.Globalization.CultureInfo.InvariantCulture)
                : d.ToString("M月d日 ddd", new System.Globalization.CultureInfo("zh-CN"));
            ValueText.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
        }
        else
        {
            ValueText.Text = Loc.Get("PickDateHint");
            ValueText.SetResourceReference(TextBlock.ForegroundProperty, "TextFaint");
        }
    }

    // ---------- 弹层 ----------

    void Field_Click(object sender, RoutedEventArgs e)
    {
        var anchor = SelectedDate ?? DateTime.Today;
        _month = new DateTime(anchor.Year, anchor.Month, 1);
        _mode = PickerMode.Days;
        BuildView();
        CalPopup.PlacementTarget = Field;
        CalPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (!CalPopup.IsOpen) return;
            if (QuickRow.Children.Count > 0 && QuickRow.Children[0] is Button firstChip)
                firstChip.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void Field_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && CalPopup.IsOpen)
        {
            CalPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    void CalPopup_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && CalPopup.IsOpen)
        {
            CalPopup.IsOpen = false;
            Field.Focus();
            e.Handled = true;
        }
    }

    void TitleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == PickerMode.Days)
        {
            _mode = PickerMode.Months;
            BuildView();
        }
        else if (_mode == PickerMode.Months)
        {
            _yearStart = ClampYearStart((_month.Year / 9) * 9);
            _mode = PickerMode.Years;
            BuildView();
        }
    }

    void PrevBtn_Click(object sender, RoutedEventArgs e)
    {
        switch (_mode)
        {
            case PickerMode.Days:
                if (_month.Year > 1 || _month.Month > 1) _month = _month.AddMonths(-1);
                break;
            case PickerMode.Months:
                if (_month.Year > 1) _month = _month.AddYears(-1);
                break;
            case PickerMode.Years:
                _yearStart = ClampYearStart(_yearStart - 9);
                break;
        }
        BuildView();
    }

    void NextBtn_Click(object sender, RoutedEventArgs e)
    {
        switch (_mode)
        {
            case PickerMode.Days:
                if (_month.Year < 9999 || _month.Month < 12) _month = _month.AddMonths(1);
                break;
            case PickerMode.Months:
                if (_month.Year < 9999) _month = _month.AddYears(1);
                break;
            case PickerMode.Years:
                _yearStart = ClampYearStart(_yearStart + 9);
                break;
        }
        BuildView();
    }

    void Pick(DateTime? date)
    {
        var normalized = date is DateTime dt ? TodoApp.Models.TodoItem.NormalizeWallClock(dt).Date : (DateTime?)null;
        _suppressNotify = true;
        try
        {
            SelectedDate = normalized;
        }
        finally
        {
            _suppressNotify = false;
        }
        CalPopup.IsOpen = false;
        NotifyDateCommitted(normalized);
        Field.Focus();
    }

    // ---------- 构建 ----------

    void BuildQuickRow()
    {
        QuickRow.Children.Clear();
        QuickRow.Children.Add(QuickChip(Loc.Get("CalToday"), () => Pick(DateTime.Today)));
        QuickRow.Children.Add(Gap(6));
        QuickRow.Children.Add(QuickChip(Loc.Get("QuickTomorrow"), () => Pick(DateTime.Today.AddDays(1))));
        QuickRow.Children.Add(Gap(6));
        QuickRow.Children.Add(QuickChip(Loc.Get("QuickNextWeek"), () => Pick(DateTime.Today.AddDays(7))));
        var clear = new Button
        {
            Style = (Style)Application.Current.FindResource("GhostBtn"),
            Content = Loc.Get("NoDeadline"),
            FontSize = 11.5,
            Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
        };
        clear.Click += (_, _) => Pick(null);
        QuickRow.Children.Add(clear);
    }

    static Border Gap(double w) => new() { Width = w };

    Button QuickChip(string text, Action act)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("ChipBtn"),
            Content = text,
            FontSize = 11.5,
            Padding = new Thickness(9, 4, 9, 4),
        };
        b.Click += (_, _) => act();
        return b;
    }

    void BuildWeekHeader()
    {
        WeekHeader.Children.Clear();
        var names = Loc.Lang == "en"
            ? new[] { "Su", "Mo", "Tu", "We", "Th", "Fr", "Sa" }
            : new[] { "日", "一", "二", "三", "四", "五", "六" };
        foreach (var n in names)
        {
            var tb = new TextBlock
            {
                Text = n,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            WeekHeader.Children.Add(tb);
        }
    }

    void BuildView()
    {
        var dayMode = _mode == PickerMode.Days;
        WeekHeader.Visibility = dayMode ? Visibility.Visible : Visibility.Collapsed;
        Days.Visibility = dayMode ? Visibility.Visible : Visibility.Collapsed;
        JumpGrid.Visibility = dayMode ? Visibility.Collapsed : Visibility.Visible;

        switch (_mode)
        {
            case PickerMode.Days:
                TitleBtn.IsHitTestVisible = true;
                TitleBtn.ToolTip = Loc.Get("Controls.DateJumpTip");
                BuildMonth();
                break;
            case PickerMode.Months:
                TitleBtn.IsHitTestVisible = true;
                TitleBtn.ToolTip = Loc.Get("Controls.DateJumpMonthTip");
                BuildMonthsJump();
                break;
            case PickerMode.Years:
                TitleBtn.IsHitTestVisible = false;
                TitleBtn.ToolTip = null;
                BuildYearsJump();
                break;
        }
        System.Windows.Automation.AutomationProperties.SetName(TitleBtn, TitleText.Text);
    }

    void BuildMonth()
    {
        TitleText.Text = Loc.Lang == "en"
            ? _month.ToString("yyyy MMMM", System.Globalization.CultureInfo.InvariantCulture)
            : _month.Year + "年" + _month.Month + "月";

        Days.Children.Clear();
        int lead = (int)_month.DayOfWeek; // 周日=0，与表头一致
        for (int i = 0; i < lead; i++)
            Days.Children.Add(new Border { Width = 30, Height = 28 });
        int total = DateTime.DaysInMonth(_month.Year, _month.Month);
        var today = DateTime.Today;
        for (int d = 1; d <= total; d++)
        {
            var date = new DateTime(_month.Year, _month.Month, d);
            var btn = new Button
            {
                Width = 30,
                Height = 28,
                FontSize = 12,
                Content = d.ToString(),
                Cursor = System.Windows.Input.Cursors.Hand,
                Style = (Style)FindResource("DayBtn"),
                Tag = SelectedDate?.Date == date ? "selected"
                    : date == today ? "today" : null,
            };
            var pickDate = date;
            btn.Click += (_, _) => Pick(pickDate);
            Days.Children.Add(btn);
        }
    }

    void BuildMonthsJump()
    {
        TitleText.Text = Loc.F("Controls.DateYearFmt", _month.Year);
        JumpGrid.Children.Clear();
        JumpGrid.Columns = 3;

        var today = DateTime.Today;
        var sel = SelectedDate;
        var enNames = System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames;
        var style = (Style)FindResource("DayBtn");

        for (int m = 1; m <= 12; m++)
        {
            var monthNum = m;
            var label = Loc.Lang == "en" ? enNames[m - 1] : m + "月";
            var isSel = sel is DateTime sd && sd.Year == _month.Year && sd.Month == m;
            var isToday = today.Year == _month.Year && today.Month == m;
            var btn = new Button
            {
                Height = 38,
                Margin = new Thickness(2),
                FontSize = 12.5,
                Content = label,
                Cursor = System.Windows.Input.Cursors.Hand,
                Style = style,
                Tag = isSel ? "selected" : isToday ? "today" : null,
            };
            btn.Click += (_, _) =>
            {
                _month = new DateTime(_month.Year, monthNum, 1);
                _mode = PickerMode.Days;
                BuildView();
            };
            JumpGrid.Children.Add(btn);
        }
    }

    void BuildYearsJump()
    {
        var endYear = _yearStart + 8;
        TitleText.Text = Loc.F("Controls.DateYearRangeFmt", _yearStart, endYear);
        JumpGrid.Children.Clear();
        JumpGrid.Columns = 3;

        var todayYear = DateTime.Today.Year;
        var selYear = SelectedDate?.Year;
        var style = (Style)FindResource("DayBtn");

        for (int y = _yearStart; y <= endYear; y++)
        {
            var yearVal = y;
            var isSel = selYear == y;
            var isToday = todayYear == y;
            var btn = new Button
            {
                Height = 48,
                Margin = new Thickness(2),
                FontSize = 13,
                Content = y.ToString(),
                Cursor = System.Windows.Input.Cursors.Hand,
                Style = style,
                Tag = isSel ? "selected" : isToday ? "today" : null,
            };
            btn.Click += (_, _) =>
            {
                _month = new DateTime(yearVal, _month.Month, 1);
                _mode = PickerMode.Months;
                BuildView();
            };
            JumpGrid.Children.Add(btn);
        }
    }

    static int ClampYearStart(int start) => Math.Clamp(start, 1, 9991);
}
