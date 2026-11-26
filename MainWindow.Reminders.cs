using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TodoApp.Services;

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
    }

    // ---------- 到期提醒 ----------

    void CheckReminders()
    {
        foreach (var vm in _all.SelectMany(v => v.Flatten()).ToList())
        {
            vm.RefreshDue();
            if (vm.IsDone || !vm.Remind || vm.DueAt is not DateTime due) continue;
            if (due <= DateTime.Now && !_notified.Contains(vm.Id))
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
            _tray?.ShowBalloonTip(4000, Loc.Get("ReminderBannerTitle"), msg, System.Windows.Forms.ToolTipIcon.Info);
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

    void BannerViewBtn_Click(object sender, RoutedEventArgs e)
    {
        HideBanner();
        if (_bannerVm is { } vm) OpenDetail(vm);
    }

    void BannerCloseBtn_Click(object sender, RoutedEventArgs e) => HideBanner();
}
