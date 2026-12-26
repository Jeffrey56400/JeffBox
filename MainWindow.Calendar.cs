using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using TodoApp.Models;
using TodoApp.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;

namespace TodoApp;

public partial class MainWindow
{
    // ---------- 日历视图（按月一次建表，选日只更新边框） ----------

    public const double CalendarCompactHeightThreshold = 452.0;

    DateTime _calMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    DateTime? _calSelected;
    bool _calMode;
    bool _calCompactMode;
    readonly Dictionary<DateTime, Border> _calCells = new();
    readonly Dictionary<DateTime, List<TodoViewModel>> _calMonthTasks = new();

    // 日历详情区的行内新建框（按所选日期缓存）：到点 / 跨零点唤醒会经 BuildCalendar → UpdateCalDetail
    // 重建详情区，选中日不变时复用原来的框，用户正在输入的文字与展开状态不被清掉
    Grid? _calQuickAddGrid;
    TextBox? _calQuickAddBox;
    DateTime _calQuickAddDay;

    void ApplyCalendarLanguage()
    {
        CalendarViewBtn.Content = _calMode ? Loc.Get("FilterAll") : Loc.Get("CalView");
        CalTodayBtn.Content = Loc.Get("CalToday");
        // 语言切换时重建行内新建框占位提示（若有未提交文字与展开态则迁移保留）
        string? pendingText = _calQuickAddBox?.Text;
        bool wasOpen = _calQuickAddGrid?.Visibility == Visibility.Visible;
        _calQuickAddGrid = null;
        _calQuickAddBox = null;
        if (_calMode)
        {
            CalWeekHeader.Children.Clear();
            BuildCalendar();
            if (wasOpen && _calQuickAddGrid != null && _calQuickAddBox != null)
            {
                _calQuickAddGrid.Visibility = Visibility.Visible;
                if (!string.IsNullOrEmpty(pendingText))
                    _calQuickAddBox.Text = pendingText;
            }
        }
    }

    void CalendarViewBtn_Click(object sender, RoutedEventArgs e) => ToggleCalendar();

    void ToggleCalendar() => SetCalendarMode(!_calMode, save: true);

    void SetCalendarMode(bool on, bool save) => SetTodoPresentation(on, timeline: false, save);

    void SetTodoPresentation(bool calendar, bool timeline, bool save)
    {
        if (_calMode == calendar && _timelineMode == timeline) return;
        if (calendar && _timelineMode)
        {
            _calSelected = _timelineDate;
            _calMonth = new DateTime(_timelineDate.Year, _timelineDate.Month, 1);
        }
        if (timeline && _calMode && _calSelected.HasValue)
            _timelineDate = _calSelected.Value.Date;
        _calMode = calendar;
        _timelineMode = timeline;
        SyncTimelineMode();
        UpdateFocusVisibility();
        if (save && _ready)
        {
            _settings.TodoCalendarView = calendar;
            _settings.TodoTimelineView = timeline;
            _settings.Save();
        }
        CalendarPanel.Visibility = _calMode ? Visibility.Visible : Visibility.Collapsed;
        ListItems.Visibility = ListToolbar.Visibility = calendar || timeline ? Visibility.Collapsed : Visibility.Visible;
        if (calendar || timeline) EmptyState.Visibility = Visibility.Collapsed;
        UpdateToggleAllBtn();
        CalendarViewBtn.Content = _calMode ? Loc.Get("FilterAll") : Loc.Get("CalView");
        if (_calMode)
        {
            if (_calSelected == null) _calSelected = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified);
            BuildCalendar();
        }
        else
        {
            ApplyFilter(); // 恢复列表态（含 EmptyState 判定）
        }
    }

    void SyncCalSelectedToCurrentMonth()
    {
        var today = DateTime.Today;
        if (_calMonth.Year == today.Year && _calMonth.Month == today.Month)
        {
            _calSelected = DateTime.SpecifyKind(today, DateTimeKind.Unspecified);
        }
        else
        {
            int day = Math.Min(_calSelected?.Day ?? 1, DateTime.DaysInMonth(_calMonth.Year, _calMonth.Month));
            _calSelected = new DateTime(_calMonth.Year, _calMonth.Month, day, 0, 0, 0, DateTimeKind.Unspecified);
        }
    }

    void CalPrevBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_calMonth.Year <= 1 && _calMonth.Month <= 1) return;
        _calMonth = _calMonth.AddMonths(-1);
        SyncCalSelectedToCurrentMonth();
        BuildCalendar();
    }

    void CalNextBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_calMonth.Year >= 9999 && _calMonth.Month >= 12) return;
        _calMonth = _calMonth.AddMonths(1);
        SyncCalSelectedToCurrentMonth();
        BuildCalendar();
    }

    void CalTodayBtn_Click(object sender, RoutedEventArgs e)
    {
        var today = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified);
        var newMonth = new DateTime(today.Year, today.Month, 1);
        if (newMonth != _calMonth)
        {
            _calMonth = newMonth;
            _calSelected = today;
            BuildCalendar();
        }
        else
        {
            SelectCalendarDay(today);
        }
    }

    /// <summary>某天的到期任务（单天兜底扫描，仅当所选日期不在当前月表时用）</summary>
    List<TodoViewModel> TasksOn(DateTime day)
    {
        if (_calMonthTasks.TryGetValue(day.Date, out var cached))
            return cached;
        return _all.SelectMany(v => v.Flatten())
            .Where(v => v.DueAt is DateTime d && d.Date == day.Date)
            .OrderBy(v => v.DueAt)
            .ToList();
    }

    void CalendarPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0)
            UpdateCalendarResponsiveLayout(e.NewSize.Height, rebuildCellsIfChanged: true);
    }

    double GetEffectiveCalendarPanelHeight()
    {
        if (CalendarPanel != null && CalendarPanel.ActualHeight > 0)
            return CalendarPanel.ActualHeight;
        double winH = ActualHeight > 0
            ? ActualHeight
            : (double.IsFinite(Height) && Height > 0 ? Height : 720.0);
        return Math.Max(180.0, winH - 210.0);
    }

    internal void UpdateCalendarResponsiveLayout(double? availableHeight = null, bool rebuildCellsIfChanged = true)
    {
        if (CalendarPanel == null || CalDetailCard == null)
            return;

        double h = availableHeight is > 0 ? availableHeight.Value : GetEffectiveCalendarPanelHeight();
        bool compact = h < CalendarCompactHeightThreshold;
        if (compact)
        {
            CalDetailCard.MaxHeight = h < 400.0
                ? Math.Clamp(Math.Floor(h * 0.33), 84.0, 110.0)
                : 135.0;
            CalDetailCard.Margin = new Thickness(0, 6, 0, 0);
            CalDetailCard.Padding = new Thickness(10, 7, 10, 7);
        }
        else
        {
            CalDetailCard.MaxHeight = 170.0;
            CalDetailCard.Margin = new Thickness(0, 10, 0, 0);
            CalDetailCard.Padding = new Thickness(12, 10, 12, 10);
        }

        bool modeChanged = compact != _calCompactMode;
        _calCompactMode = compact;
        if (modeChanged && rebuildCellsIfChanged && _calMode && _calCells.Count > 0)
            BuildCalendar();
    }

    void BuildCalendar()
    {
        UpdateCalendarResponsiveLayout(rebuildCellsIfChanged: false);

        // 标题
        CalTitle.Text = Loc.Lang == "en"
            ? _calMonth.ToString("yyyy MMMM", CultureInfo.InvariantCulture)
            : _calMonth.Year + "年" + _calMonth.Month + "月";

        // 星期表头（周日开头，与日期选择弹层一致）——每次重建并走主题资源引用，
        // 保证语言切换与主题切换后表头即时跟随（与 DateField.BuildWeekHeader 同写法）
        CalWeekHeader.Children.Clear();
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
            CalWeekHeader.Children.Add(tb);
        }

        // 单遍扫描当月全部任务（O(N) 代替原 30*O(N)）
        _calMonthTasks.Clear();
        var first = _calMonth;
        foreach (var vm in _all.SelectMany(v => v.Flatten()))
        {
            if (vm.DueAt is not DateTime d) continue;
            if (d.Year != first.Year || d.Month != first.Month) continue;
            var key = d.Date;
            if (!_calMonthTasks.TryGetValue(key, out var list))
            {
                list = new List<TodoViewModel>();
                _calMonthTasks[key] = list;
            }
            list.Add(vm);
        }
        foreach (var list in _calMonthTasks.Values)
            list.Sort((a, b) => Nullable.Compare(a.DueAt, b.DueAt));

        CalDays.Children.Clear();
        _calCells.Clear();
        int lead = (int)first.DayOfWeek; // 周日=0
        int days = DateTime.DaysInMonth(first.Year, first.Month);
        var today = DateTime.Today;
        for (int i = 0; i < lead; i++)
            CalDays.Children.Add(new Border());
        for (int d = 1; d <= days; d++)
        {
            var date = new DateTime(first.Year, first.Month, d, 0, 0, 0, DateTimeKind.Unspecified);
            var tasks = _calMonthTasks.TryGetValue(date, out var list) ? list : [];
            var cell = BuildDayCell(date, tasks, today);
            _calCells[date] = cell;
            CalDays.Children.Add(cell);
        }
        UpdateCalDetail();
    }

    void SelectCalendarDay(DateTime date)
    {
        if (_calSelected is DateTime prev && _calCells.TryGetValue(prev.Date, out var oldCell))
        {
            bool hadTasks = _calMonthTasks.TryGetValue(prev.Date, out var pt) && pt.Count > 0;
            if (hadTasks)
            {
                oldCell.SetResourceReference(Border.BorderBrushProperty, Theme.CardBorderBrushKey);
                oldCell.BorderThickness = new Thickness(1);
            }
            else
            {
                oldCell.SetResourceReference(Border.BorderBrushProperty, "Line");
                oldCell.BorderThickness = new Thickness(0.75);
            }
        }
        _calSelected = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        if (_calCells.TryGetValue(_calSelected.Value, out var newCell))
        {
            newCell.SetResourceReference(Border.BorderBrushProperty, "Accent");
            newCell.BorderThickness = new Thickness(1.5);
        }
        UpdateCalDetail();
    }

    Border BuildDayCell(DateTime date, IReadOnlyList<TodoViewModel> tasks, DateTime today)
    {
        bool isToday = date == today;
        bool selected = _calSelected == date;
        bool hasTasks = tasks.Count > 0;
        bool overdue = date < today && tasks.Any(t => !t.IsDone);
        bool compact = _calCompactMode;

        var cell = new Border
        {
            CornerRadius = new CornerRadius(compact ? 6 : 7),
            Padding = compact ? new Thickness(4, 1, 4, 1) : new Thickness(5, 3, 5, 4),
            Margin = new Thickness(compact ? 1.0 : 1.5),
            ClipToBounds = true,
            SnapsToDevicePixels = true,
            BorderThickness = new Thickness(selected ? 1.5 : hasTasks ? 1 : 0.75),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = date,
        };
        var taskBgKey = Theme.HasBrush("CalTaskBg") ? "CalTaskBg" : "SegCheckedBg";
        var emptyBgKey = Theme.HasBrush("CalEmptyBg") ? "CalEmptyBg" : (Theme.Current == Theme.Dark ? "Card" : "Pill");
        cell.SetResourceReference(Border.BackgroundProperty, hasTasks ? taskBgKey : emptyBgKey);
        if (selected)
            cell.SetResourceReference(Border.BorderBrushProperty, "Accent");
        else if (hasTasks)
            cell.SetResourceReference(Border.BorderBrushProperty, Theme.CardBorderBrushKey);
        else
            cell.SetResourceReference(Border.BorderBrushProperty, "Line");
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var num = new TextBlock
        {
            Text = date.Day.ToString(CultureInfo.InvariantCulture),
            FontSize = compact ? 11 : 12,
            FontWeight = isToday || hasTasks ? FontWeights.SemiBold : FontWeights.Normal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = compact ? new Thickness(0, 0, 1, 0) : new Thickness(0, 0, 2, 2),
        };
        num.SetResourceReference(TextBlock.ForegroundProperty,
            isToday ? "Accent" : overdue ? "Danger" : hasTasks ? "TextMain" : "TextSub");
        Grid.SetRow(num, 0);
        grid.Children.Add(num);

        if (compact)
        {
            if (hasTasks)
            {
                var dots = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(1, 0, 0, 0),
                };
                int maxDots = Math.Min(3, tasks.Count);
                for (int i = 0; i < maxDots; i++)
                {
                    var t = tasks[i];
                    var dot = new System.Windows.Shapes.Ellipse
                    {
                        Width = 4.5,
                        Height = 4.5,
                        Margin = new Thickness(0, 0, 2.5, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    string dotKey = t.IsDone ? "TextSub" : (date < today ? "Danger" : "Accent");
                    dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotKey);
                    dots.Children.Add(dot);
                }
                Grid.SetRow(dots, 1);
                grid.Children.Add(dots);
            }
        }
        else
        {
            var list = new StackPanel();
            int shown = 0;
            foreach (var t in tasks)
            {
                if (shown >= 2)
                {
                    var moreTb = new TextBlock
                    {
                        Text = "+" + (tasks.Count - 2).ToString(CultureInfo.InvariantCulture),
                        FontSize = 10,
                        Margin = new Thickness(2, 1, 0, 0),
                    };
                    moreTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
                    list.Children.Add(moreTb);
                    break;
                }
                var itemTb = new TextBlock
                {
                    Text = (t.IsDone ? "✓ " : "• ") + t.Text,
                    FontSize = 10,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 0, 0, 0),
                };
                itemTb.SetResourceReference(TextBlock.ForegroundProperty, t.IsDone ? "TextSub" : "TextBody");
                list.Children.Add(itemTb);
                shown++;
            }
            Grid.SetRow(list, 1);
            grid.Children.Add(list);
        }
        cell.Child = grid;

        cell.MouseLeftButtonUp += (_, _) => SelectCalendarDay(date);
        return cell;
    }

    void UpdateCalDetail()
    {
        if (_calSelected is not DateTime day)
        {
            CalDetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        var tasks = TasksOn(day);
        CalDetailCard.Visibility = Visibility.Visible;
        // 重建会把正在输入的行内新建框从树里摘掉：先记下复用时它是否持有键盘焦点，放回后还原
        bool reuseQuickAdd = _calQuickAddGrid != null && _calQuickAddBox != null && _calQuickAddDay == day.Date;
        bool quickBoxHadFocus = reuseQuickAdd && _calQuickAddBox!.IsKeyboardFocused;
        CalTaskList.Children.Clear();

        var header = new Grid { Margin = new Thickness(2, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bool crossYear = day.Year != DateTime.Today.Year;
        string dateFmt = Loc.Lang == "en"
            ? (crossYear ? "ddd, MMM d, yyyy" : "ddd, MMM d")
            : (crossYear ? "yyyy年M月d日 dddd" : "M月d日 dddd");
        var title = new TextBlock
        {
            Text = day.ToString(dateFmt,
                    Loc.Lang == "en"
                        ? CultureInfo.InvariantCulture
                        : new CultureInfo("zh-CN"))
                + " · " + tasks.Count.ToString(CultureInfo.InvariantCulture),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
        Grid.SetColumn(title, 0);
        header.Children.Add(title);

        var newOnDayBtn = new Button
        {
            Style = (Style)FindResource("ChipBtn"),
            Content = Loc.Get("Todo.CalNewOnDay"),
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11,
        };
        Grid.SetColumn(newOnDayBtn, 1);
        header.Children.Add(newOnDayBtn);
        CalTaskList.Children.Add(header);

        // 行内新建框（点击「+ 在该日新建」展开，Enter 立即添加在该日 09:00）
        Grid quickAddGrid;
        TextBox quickBox;
        if (reuseQuickAdd)
        {
            quickAddGrid = _calQuickAddGrid!;
            quickBox = _calQuickAddBox!;
        }
        else
        {
            quickAddGrid = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
            quickBox = new TextBox
            {
                Style = (Style)FindResource("SubAddBox"),
                Tag = day,
            };
            var quickHint = new TextBlock
            {
                Text = Loc.Get("Todo.CalNewPlaceholder"),
                FontSize = 11.5,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            quickHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            quickBox.TextChanged += (_, _) =>
                quickHint.Visibility = string.IsNullOrEmpty(quickBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            quickBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    var txt = quickBox.Text.Trim();
                    if (txt.Length > 0)
                    {
                        e.Handled = true;
                        quickBox.Clear();
                        quickAddGrid.Visibility = Visibility.Collapsed;
                        var item = new TodoItem
                        {
                            Text = txt,
                            DueAt = DateTime.SpecifyKind(day.Date.AddHours(9), DateTimeKind.Unspecified),
                        };
                        var created = new TodoViewModel(item);
                        Attach(created);
                        _all.Insert(0, created);
                        ApplyFilter();
                        ScheduleTodoSave();
                        BuildCalendar();
                        RescheduleReminderTimer();
                    }
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    quickBox.Clear();
                    quickAddGrid.Visibility = Visibility.Collapsed;
                }
            };
            quickAddGrid.Children.Add(quickBox);
            quickAddGrid.Children.Add(quickHint);
            _calQuickAddGrid = quickAddGrid;
            _calQuickAddBox = quickBox;
            _calQuickAddDay = day.Date;
        }
        CalTaskList.Children.Add(quickAddGrid);
        if (quickBoxHadFocus)
            quickBox.Focus();

        newOnDayBtn.Click += (_, _) =>
        {
            quickAddGrid.Visibility = Visibility.Visible;
            quickBox.Focus();
        };

        if (tasks.Count == 0)
        {
            var emptyTb = new TextBlock
            {
                Text = Loc.Get("CalNoDue"),
                FontSize = 12,
                Margin = new Thickness(2, 2, 0, 4),
            };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            CalTaskList.Children.Add(emptyTb);
            return;
        }
        foreach (var vm in tasks)
        {
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var cb = new CheckBox
            {
                Style = (Style)FindResource("MiniCheck"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                DataContext = vm,
                Tag = vm.Id,
            };
            System.Windows.Automation.AutomationProperties.SetName(cb, vm.Text);
            cb.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new Binding(nameof(TodoViewModel.IsDone)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(cb, 0);
            rowGrid.Children.Add(cb);

            var titleTb = new TextBlock
            {
                Text = vm.Text,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextDecorations = vm.IsDone ? TextDecorations.Strikethrough : null,
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, vm.IsDone ? "TextSub" : "TextBody");
            var metaTb = new TextBlock
            {
                Text = (vm.DueAt is DateTime du ? du.ToString("HH:mm", CultureInfo.InvariantCulture) + " · " : "")
                       + Loc.F("MetaPriorityFmt", Loc.PriorityName(vm.Priority)),
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
            };
            metaTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            var stack = new StackPanel { Children = { titleTb, metaTb } };
            Grid.SetColumn(stack, 1);
            rowGrid.Children.Add(stack);

            var row = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 9, 6),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = System.Windows.Input.Cursors.Hand,
                SnapsToDevicePixels = true,
                Child = rowGrid,
            };
            row.SetResourceReference(Border.BackgroundProperty, "Surface2");
            row.SetResourceReference(Border.BorderBrushProperty, "Line");
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && FindParent<CheckBox>(src) != null)
                    return;
                e.Handled = true;
                OpenDetail(vm);
            };
            CalTaskList.Children.Add(row);
        }
    }
}
