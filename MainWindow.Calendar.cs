using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    // ---------- 日历视图 ----------

    DateTime _calMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    DateTime? _calSelected;
    bool _calMode;

    void ApplyCalendarLanguage()
    {
        CalendarViewBtn.Content = _calMode ? Loc.Get("FilterAll") : Loc.Get("CalView");
        CalTodayBtn.Content = Loc.Get("CalToday");
        if (_calMode) { CalWeekHeader.Children.Clear(); BuildCalendar(); }
    }

    void CalendarViewBtn_Click(object sender, RoutedEventArgs e) => ToggleCalendar();

    void ToggleCalendar()
    {
        _calMode = !_calMode;
        CalendarPanel.Visibility = _calMode ? Visibility.Visible : Visibility.Collapsed;
        var sv = ListItems.Parent as ScrollViewer;
        if (sv != null) sv.Visibility = _calMode ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = _calMode ? Visibility.Collapsed : EmptyState.Visibility;
        CalendarViewBtn.Content = _calMode ? Loc.Get("FilterAll") : Loc.Get("CalView");
        if (_calMode)
        {
            if (_calSelected == null) _calSelected = DateTime.Today;
            BuildCalendar();
        }
        else
        {
            ApplyFilter(); // 恢复列表态（含 EmptyState 判定）
        }
    }

    void CalPrevBtn_Click(object sender, RoutedEventArgs e)
    {
        _calMonth = _calMonth.AddMonths(-1);
        BuildCalendar();
    }

    void CalNextBtn_Click(object sender, RoutedEventArgs e)
    {
        _calMonth = _calMonth.AddMonths(1);
        BuildCalendar();
    }

    void CalTodayBtn_Click(object sender, RoutedEventArgs e)
    {
        _calMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        _calSelected = DateTime.Today;
        BuildCalendar();
    }

    /// <summary>某天的到期任务（树内任意层级）</summary>
    List<TodoViewModel> TasksOn(DateTime day) =>
        _all.SelectMany(v => v.Flatten())
            .Where(v => v.DueAt is DateTime d && d.Date == day)
            .OrderBy(v => v.DueAt)
            .ToList();

    void BuildCalendar()
    {
        // 标题
        CalTitle.Text = Loc.Lang == "en"
            ? _calMonth.ToString("yyyy MMMM", System.Globalization.CultureInfo.InvariantCulture)
            : _calMonth.Year + "年" + _calMonth.Month + "月";

        // 星期表头（周日开头，与日期选择弹层一致）
        if (CalWeekHeader.Children.Count == 0)
        {
            var names = Loc.Lang == "en"
                ? new[] { "Su", "Mo", "Tu", "We", "Th", "Fr", "Sa" }
                : new[] { "日", "一", "二", "三", "四", "五", "六" };
            foreach (var n in names)
                CalWeekHeader.Children.Add(new TextBlock
                {
                    Text = n,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Theme.Brush("TextSub"),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                });
        }

        CalDays.Children.Clear();
        var first = _calMonth;
        int lead = (int)first.DayOfWeek; // 周日=0
        int days = DateTime.DaysInMonth(first.Year, first.Month);
        var today = DateTime.Today;
        for (int i = 0; i < lead; i++)
            CalDays.Children.Add(new Border());
        for (int d = 1; d <= days; d++)
        {
            var date = new DateTime(first.Year, first.Month, d);
            var tasks = TasksOn(date);
            CalDays.Children.Add(BuildDayCell(date, tasks, today));
        }
        UpdateCalDetail();
    }

    Border BuildDayCell(DateTime date, List<TodoViewModel> tasks, DateTime today)
    {
        bool isToday = date == today;
        bool selected = _calSelected == date;
        bool overdue = date < today && tasks.Any(t => !t.IsDone);

        var cell = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(5, 3, 5, 4),
            Margin = new Thickness(1.5),
            ClipToBounds = true,

            Background = tasks.Count > 0 ? Theme.Brush("Card") : Theme.Brush("Pill"),
            BorderBrush = selected ? Theme.Brush("Accent") : null,
            BorderThickness = new Thickness(selected ? 1.6 : 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = date,
            Effect = tasks.Count > 0
                ? new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 10, ShadowDepth = 1, Direction = 270, Opacity = 0.07, Color = ColorFromHex("#3A4160"),
                }
                : null,
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var num = new TextBlock
        {
            Text = date.Day.ToString(),
            FontSize = 12,
            FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isToday
                ? Theme.Brush("Accent")
                : overdue ? Theme.Brush("Danger") : Theme.Brush("TextSub"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 2, 2),
        };
        Grid.SetRow(num, 0);
        grid.Children.Add(num);

        var list = new StackPanel();
        int shown = 0;
        foreach (var t in tasks)
        {
            if (shown >= 2)
            {
                list.Children.Add(new TextBlock
                {
                    Text = "+" + (tasks.Count - 2),
                    FontSize = 10,
                    Foreground = Theme.Brush("TextFaint"),
                    Margin = new Thickness(2, 1, 0, 0),
                });
                break;
            }
            list.Children.Add(new TextBlock
            {
                Text = (t.IsDone ? "✓ " : "• ") + t.Text,
                FontSize = 10,
                Foreground = t.IsDone ? Theme.Brush("TextFaint") : Theme.Brush("TextBody"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = t.IsDone ? 0.65 : 1,
                Margin = new Thickness(2, 0, 0, 0),
            });
            shown++;
        }
        Grid.SetRow(list, 1);
        grid.Children.Add(list);
        cell.Child = grid;

        cell.MouseLeftButtonUp += (_, _) =>
        {
            _calSelected = date;
            BuildCalendar();
        };
        return cell;
    }

    static System.Windows.Media.Color ColorFromHex(string hex) =>
        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    void UpdateCalDetail()
    {
        if (_calSelected is not DateTime day)
        {
            CalDetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        var tasks = TasksOn(day);
        CalDetailCard.Visibility = Visibility.Visible;
        CalTaskList.Children.Clear();
        var title = new TextBlock
        {
            Text = day.ToString(Loc.Lang == "en" ? "ddd, MMM d" : "M月d日 dddd",
                    Loc.Lang == "en"
                        ? System.Globalization.CultureInfo.InvariantCulture
                        : new System.Globalization.CultureInfo("zh-CN"))
                + " · " + tasks.Count,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Brush("TextSub"),
            Margin = new Thickness(2, 0, 0, 6),
        };
        CalTaskList.Children.Add(title);
        if (tasks.Count == 0)
        {
            CalTaskList.Children.Add(new TextBlock
            {
                Text = Loc.Get("CalNoDue"),
                FontSize = 12,
                Foreground = Theme.Brush("TextFaint"),
                Margin = new Thickness(2, 2, 0, 4),
            });
            return;
        }
        foreach (var vm in tasks)
        {
            var row = new Border
            {
                Background = Theme.Brush("Surface2"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = System.Windows.Input.Cursors.Hand,
                Opacity = vm.IsDone ? 0.62 : 1,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = vm.Text,
                            FontSize = 12.5,
                            FontWeight = FontWeights.Medium,
                            Foreground = Theme.Brush("TextBody"),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                        new TextBlock
                        {
                            Text = (vm.DueAt is DateTime du ? du.ToString("HH:mm") + " · " : "")
                                   + Loc.F("MetaPriorityFmt", Loc.PriorityName(vm.Priority)),
                            FontSize = 10.5,
                            Foreground = Theme.Brush("TextFaint"),
                            Margin = new Thickness(0, 2, 0, 0),
                        },
                    },
                },
            };
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                OpenDetail(vm);
            };
            CalTaskList.Children.Add(row);
        }
    }
}
