using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValueName = "JeffBox";

    long _settingsShownAt;     // 设置浮层独立计时
    AppSettings _settings = new();
    bool _posComboReady;

    void SyncCloseBehavior()
    {
        if (CloseTrayRadio == null) return;
        CloseTrayRadio.IsChecked = _settings.MinimizeToTray;
        CloseExitRadio.IsChecked = !_settings.MinimizeToTray;
    }

    // ---------- 开机自启 ----------

    void SetAutoStart(bool on)
    {
        if (AppPaths.IsSandbox) return;
        try
        {
            if (on)
            {
                if (string.IsNullOrEmpty(Environment.ProcessPath)) return;
                App.SetRegistryValueIfChanged(Registry.CurrentUser, RunKeyPath, RunValueName,
                    $"\"{Environment.ProcessPath}\" --minimized");
            }
            else
            {
                using var existing = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                if (existing?.GetValue(RunValueName) == null) return;
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.DeleteValue(RunValueName, false);
            }
        }
        catch
        {
            ShowTrayWarning(Loc.Get("SettingsTitle"), Loc.Get("ImportFailed"));
        }
    }

    // ---------- 打开位置 ----------

    void RebuildOpenPosItems()
    {
        OpenPosCombo.Items.Clear();
        OpenPosCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("OpenPosRemember"), Tag = "remember" });
        OpenPosCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("OpenPosScreen"), Tag = "screen" });
        OpenPosCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("OpenPosNear"), Tag = "near" });
        SyncOpenPos();
    }

    void SyncOpenPos()
    {
        var v = _settings.OpenPosition;
        int idx = v == "screen" ? 1 : v == "near" ? 2 : 0;
        if (OpenPosCombo.SelectedIndex != idx) OpenPosCombo.SelectedIndex = idx;
    }

    void OpenPosCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_posComboReady || OpenPosCombo.SelectedItem is not ComboBoxItem it) return;
        var v = it.Tag as string ?? "remember";
        if (_settings.OpenPosition == v) return;
        _settings.OpenPosition = v;
        _settings.Save();
    }

    // ---------- 语言 ----------

    void ApplyLanguage()
    {
        Title = Loc.Get("AppTitle");
        AppTitleTb.Text = Title;
        MinBtn.ToolTip = Loc.Get("Minimize");
        MaxBtn.ToolTip = Loc.Get("Shell.MaxBtnTip");
        SettingsBtn.ToolTip = Loc.Get("SettingsTip");

        // 设置浮层
        SettingsTitleTb.Text = Loc.Get("SettingsTitle");
        LangLabelTb.Text = Loc.Get("LangLabel");
        ThemeLabelTb.Text = Loc.Get("ThemeLabel");
        SetThemeLight.Content = Loc.Get("ThemeLight");
        SetThemeDark.Content = Loc.Get("ThemeDark");
        CloseBehaviorLabelTb.Text = Loc.Get("CloseBehaviorLabel");
        CloseTrayRadio.Content = Loc.Get("MinimizeToTray");
        CloseExitRadio.Content = Loc.Get("ExitDirectly");
        AutoStartLabelTb.Text = Loc.Get("AutoStartLabel");
        AutoStartHintTb.Text = Loc.Get("AutoStartHint");
        OpenPosLabelTb.Text = Loc.Get("OpenPosLabel");
        RebuildOpenPosItems();
        _posComboReady = true;
        LaunchHideLabelTb.Text = Loc.Get("Shell.LaunchHideLabel");
        LaunchHideToggleTb.Text = Loc.Get("Shell.LaunchHideToggle");
        SyncLaunchHide();
        HotkeyLabelTb.Text = Loc.Get("HotkeyLabel");
        HkMain.RefreshLocale();
        HkTodo.RefreshLocale();
        HkMd.RefreshLocale();
        HkLaunch.RefreshLocale();
        BackupLabelTb.Text = Loc.Get("BackupLabel");
        BackupExportBtn.Content = Loc.Get("BackupExport");
        BackupImportBtn.Content = Loc.Get("BackupImport");
        BackupHintTb.Text = Loc.Get("BackupHint");
        MdAssocLabelTb.Text = Loc.Get("MdAssocLabel");
        MdAssocToggleTb.Text = Loc.Get("MdAssocToggle");
        SettingsAboutTb.Text = Loc.F("AboutFmt", AppVersion);

        // 托盘菜单文本（重建）
        if (_tray != null)
        {
            _tray.ContextMenu = BuildTrayMenu();
            UpdateTrayText();
        }

        LangZh.IsChecked = Loc.Lang == "zh";
        LangEn.IsChecked = Loc.Lang == "en";
        SyncThemeChecks();

        _launchView?.RefreshLocale();

        UpdateCloseTooltip();
        UpdateHotkeyPill();

        ApplyTodoLanguage();
    }

    // ---------- 设置浮层 ----------

    void SettingsBtn_Click(object sender, RoutedEventArgs e) => ShowSettings();

    void ShowSettings()
    {
        LangZh.IsChecked = Loc.Lang == "zh";
        LangEn.IsChecked = Loc.Lang == "en";
        SyncThemeChecks();
        SyncCloseBehavior();
        AutoStartToggle.IsChecked = _settings.AutoStart;
        SyncLaunchHide();
        SyncMdAssoc();
        SyncHotkeyChecks();

        SettingsOverlay.Visibility = Visibility.Visible;
        _settingsShownAt = Environment.TickCount64;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        var scale = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        SettingsMask.BeginAnimation(UIElement.OpacityProperty, fade);
        SettingsCard.BeginAnimation(UIElement.OpacityProperty, fade);
        SettingsScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        SettingsScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
    }

    void CloseSettings() => SettingsOverlay.Visibility = Visibility.Collapsed;

    void SettingsMask_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Environment.TickCount64 - _settingsShownAt < 400) return; // 防双击误关
        CloseSettings();
    }

    void SettingsCloseBtn_Click(object sender, RoutedEventArgs e) => CloseSettings();

    void LangZh_Checked(object sender, RoutedEventArgs e) => SwitchLanguage("zh");

    void LangEn_Checked(object sender, RoutedEventArgs e) => SwitchLanguage("en");

    void SetThemeLight_Checked(object sender, RoutedEventArgs e) => SwitchTheme(Theme.Light);

    void SetThemeDark_Checked(object sender, RoutedEventArgs e) => SwitchTheme(Theme.Dark);

    void SwitchTheme(string theme)
    {
        if (_settings.Theme == theme) return;
        _settings.Theme = theme;
        _settings.Save();
        Theme.Apply(theme);
        SyncThemeChecks();
    }

    void SyncThemeChecks()
    {
        if (SetThemeLight == null) return;
        SetThemeLight.IsChecked = _settings.Theme != Theme.Dark;
        SetThemeDark.IsChecked = _settings.Theme == Theme.Dark;
    }

    void SwitchLanguage(string lang)
    {
        if (Loc.Lang == lang) return;
        Loc.SetLang(lang);
        _settings.Language = lang;
        _settings.Save();
        ApplyLanguage();
    }

    void CloseTrayRadio_Checked(object sender, RoutedEventArgs e) => SetCloseBehavior(true);

    void CloseExitRadio_Checked(object sender, RoutedEventArgs e) => SetCloseBehavior(false);

    void SetCloseBehavior(bool minimizeToTray)
    {
        if (_settings.MinimizeToTray == minimizeToTray) return;
        _settings.MinimizeToTray = minimizeToTray;
        _settings.Save();
        UpdateCloseTooltip();
        if (_trayToggleItem != null) _trayToggleItem.IsChecked = minimizeToTray;
    }

    void AutoStartToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (AutoStartToggle.IsChecked == null) return;
        var on = AutoStartToggle.IsChecked == true;
        if (_settings.AutoStart == on) return;
        _settings.AutoStart = on;
        _settings.Save();
        SetAutoStart(on);
    }

    // ---------- MD 文件关联 ----------

    void MdAssocToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (MdAssocToggle.IsChecked == null) return;
        var on = MdAssocToggle.IsChecked == true;
        if (_settings.MdAssociate == on) return;
        _settings.MdAssociate = on;
        _settings.Save();
        ApplyMdAssociation(on);
    }

    void ApplyMdAssociation(bool on)
    {
        if (AppPaths.IsSandbox) return;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            App.SetRegistryValueIfChanged(Registry.CurrentUser, @"Software\Classes\JeffBox.Markdown",
                "", "JeffBox Markdown Document");
            App.SetRegistryValueIfChanged(Registry.CurrentUser, @"Software\Classes\JeffBox.Markdown\shell\open\command",
                "", $"\"{exe}\" \"%1\"");
            App.SetRegistryValueIfChanged(Registry.CurrentUser, @"Software\Classes\JeffBox.Markdown\DefaultIcon",
                "", $"\"{exe}\"");

            if (on)
            {
                foreach (var extName in new[] { ".md", ".markdown" })
                {
                    App.SetRegistryValueIfChanged(Registry.CurrentUser, @"Software\Classes\" + extName,
                        "", "JeffBox.Markdown");
                    App.SetRegistryValueIfChanged(Registry.CurrentUser, @"Software\Classes\" + extName + @"\OpenWithProgids",
                        "JeffBox.Markdown", string.Empty);
                }
            }
            else
            {
                foreach (var extName in new[] { ".md", ".markdown" })
                {
                    using var ro = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + extName, writable: false);
                    if (ro?.GetValue("") as string != "JeffBox.Markdown") continue;
                    using var rw = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + extName, writable: true);
                    rw?.SetValue("", "");
                }
            }
        }
        catch
        {
            ShowTrayWarning(Loc.Get("ImportFailed"));
        }
    }

    void SyncMdAssoc()
    {
        if (MdAssocToggle == null) return;
        MdAssocToggle.IsChecked = _settings.MdAssociate;
    }

    void SyncLaunchHide()
    {
        if (LaunchHideToggle == null) return;
        LaunchHideToggle.IsChecked = AppSettings.Current.HideAfterLaunch;
    }

    void LaunchHideToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (LaunchHideToggle.IsChecked == null) return;
        var on = LaunchHideToggle.IsChecked == true;
        var cur = AppSettings.Current;
        if (cur.HideAfterLaunch == on) return;
        cur.HideAfterLaunch = on;
        cur.Save();
    }
}
