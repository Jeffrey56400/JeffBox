using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TodoApp.Services;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace TodoApp;

public partial class MainWindow
{
    // 到期提醒（递归覆盖所有层级）
    readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    readonly HashSet<Guid> _notified = new();
    readonly DispatcherTimer _bannerTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    TodoViewModel? _bannerVm;
    int _bannerGen;            // 横幅动画代际，防止旧动画 Completed 误关新横幅

    void InitReminders()
    {
        _reminderTimer.Tick += (_, _) => CheckReminders();
        _bannerTimer.Tick += (_, _) => HideBanner();
    }

    void MarkInitialOverdueReminders()
    {
        // 启动前就已过期的提醒不再弹横幅，只通过卡片红色胶囊提示
        var now = DateTime.Now;
        foreach (var vm in _all.SelectMany(v => v.Flatten()))
            if (vm.Remind && vm.DueAt is DateTime d && d <= now)
                _notified.Add(vm.Id);
    }

    void StartReminderTimer() => _reminderTimer.Start();

    void ApplyRemindersLanguage()
    {
        BannerTitleTb.Text = Loc.Get("ReminderBannerTitle");
        BannerViewBtn.Content = Loc.Get("View");
        BannerSnooze15mBtn.Content = Loc.Get("Todo.Snooze15m");
        BannerSnooze1hBtn.Content = Loc.Get("Todo.Snooze1h");
        BannerSnoozeTomorrowBtn.Content = Loc.Get("Todo.SnoozeTomorrow");
    }

    // ---------- 到期提醒 ----------

    void CheckReminders()
    {
        var now = DateTime.Now;
        foreach (var vm in _all.SelectMany(v => v.Flatten()).ToList())
        {
            vm.RefreshDue();
            if (vm.IsDone || !vm.Remind || vm.DueAt is not DateTime due) continue;
            if (due <= now && !_notified.Contains(vm.Id))
            {
                _notified.Add(vm.Id);
                ShowBanner(vm);
            }
        }
    }

    void ShowBanner(TodoViewModel vm)
    {
        _bannerVm = vm;
        _bannerGen++;
        var msg = Loc.F("OverdueBannerFmt", vm.Text);

        if (!IsVisible)
        {
            NotifyTrayReminder(Loc.Get("ReminderBannerTitle"), msg);
            return;
        }

        BannerMsg.Text = msg;
        BannerHost.Visibility = Visibility.Visible;

        var slide = new DoubleAnimation(-70, 0, TimeSpan.FromMilliseconds(300))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300));
        BannerShift.BeginAnimation(TranslateTransform.YProperty, slide);
        BannerCard.BeginAnimation(UIElement.OpacityProperty, fade);
        _bannerTimer.Stop();
        _bannerTimer.Start();
    }

    void NotifyTrayReminder(string title, string msg)
    {
        // 待 shell 合入 ShowTrayInfo 后切为 ShowTrayInfo(title, msg)
        _tray?.ShowBalloonTip(4000, title, msg, System.Windows.Forms.ToolTipIcon.Info);
    }

    void HideBanner()
    {
        _bannerTimer.Stop();
        _bannerGen++;
        var gen = _bannerGen;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) =>
        {
            if (gen == _bannerGen) // 期间若弹出新横幅则不动
                BannerHost.Visibility = Visibility.Collapsed;
        };
        BannerCard.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    void BannerCard_MouseEnter(object sender, MouseEventArgs e) => _bannerTimer.Stop();

    void BannerCard_MouseLeave(object sender, MouseEventArgs e)
    {
        if (BannerHost.Visibility == Visibility.Visible)
            _bannerTimer.Start();
    }

    void BannerViewBtn_Click(object sender, RoutedEventArgs e)
    {
        HideBanner();
        if (_bannerVm is { } vm) OpenDetail(vm);
    }

    void BannerSnooze15m_Click(object sender, RoutedEventArgs e)
        => SnoozeBannerBy(DateTime.Now.AddMinutes(15));

    void BannerSnooze1h_Click(object sender, RoutedEventArgs e)
        => SnoozeBannerBy(DateTime.Now.AddHours(1));

    void BannerSnoozeTomorrow_Click(object sender, RoutedEventArgs e)
    {
        var time = _bannerVm?.DueAt is DateTime cur ? cur.TimeOfDay : TimeSpan.FromHours(9);
        SnoozeBannerBy(DateTime.Today.AddDays(1).Add(time));
    }

    void SnoozeBannerBy(DateTime newDue)
    {
        var vm = _bannerVm;
        HideBanner();
        if (vm == null) return;
        vm.Remind = true;
        vm.DueAt = newDue;
        if (_detailVm != null && ReferenceEquals(_detailVm, vm))
        {
            _populatingDetail = true;
            DueDatePicker.SelectedDate = newDue.Date;
            HourCombo.SelectedIndex = newDue.Hour;
            MinCombo.SelectedIndex = Math.Clamp((int)Math.Round(newDue.Minute / 5.0), 0, 11);
            UpdateDetailRemindEnabled(true);
            _populatingDetail = false;
        }
    }

    void BannerCloseBtn_Click(object sender, RoutedEventArgs e) => HideBanner();
}
