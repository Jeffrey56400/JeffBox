using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace TodoApp;

public partial class MainWindow
{
    long _settingsShownAt;     // 设置浮层独立计时
    AppSettings _settings = new();
    bool _posComboReady;
    IInputElement? _settingsReturnFocus;
    bool _checkingUpdates;
    bool _removingIntegration;

    void SyncCloseBehavior()
    {
        if (CloseTrayRadio == null) return;
        CloseTrayRadio.IsChecked = _settings.MinimizeToTray;
        CloseExitRadio.IsChecked = !_settings.MinimizeToTray;
    }

    // ---------- 开机自启 ----------

    void SetAutoStart(bool on)
    {
        try
        {
            SystemIntegration.SetAutoStart(on);
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.SetAutoStart", ex);
            ShowTrayWarning(Loc.Get("SettingsTitle"), Loc.Get("Shell.AutoStartFail"));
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
        UpdatePinButtonState();

        // 设置浮层
        SettingsTitleTb.Text = Loc.Get("SettingsTitle");
        LangLabelTb.Text = Loc.Get("LangLabel");
        ThemeLabelTb.Text = Loc.Get("ThemeLabel");
        SetThemeLight.Content = Loc.Get("ThemeLight");
        SetThemeDark.Content = Loc.Get("ThemeDark");
        SetThemeSystem.Content = Loc.Get("Shell.ThemeSystem");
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
        ApplyHwMonitorLanguage();
        BackupLabelTb.Text = Loc.Get("BackupLabel");
        BackupExportBtn.Content = Loc.Get("BackupExport");
        BackupImportBtn.Content = Loc.Get("BackupImport");
        BackupHintTb.Text = Loc.Get("BackupHint");
        MdAssocLabelTb.Text = Loc.Get("MdAssocLabel");
        MdAssocToggleTb.Text = Loc.Get("MdAssocToggle");
        SysIntLabelTb.Text = Loc.Get("Shell.SystemIntegrationLabel");
        RemoveIntegrationBtn.Content = Loc.Get("Shell.RemoveIntegrationBtn");
        RemoveIntegrationHintTb.Text = Loc.Get("Shell.RemoveIntegrationHint");
        SettingsAboutTb.Text = AppPaths.IsPortable
            ? Loc.F("AboutFmt", AppVersion) + " · " + Loc.Get("Shell.PortableBadge")
            : Loc.F("AboutFmt", AppVersion);
        if (!_checkingUpdates)
            CheckUpdateBtn.Content = Loc.Get("Shell.UpdateBtn");
        UpdateFirstRunGuideText();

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
        if (SettingsOverlay.Visibility != Visibility.Visible)
        {
            var curFocus = Keyboard.FocusedElement;
            if (curFocus is DependencyObject dob && !IsDescendantOrOwnedPopup(dob, SettingsOverlay))
                _settingsReturnFocus = curFocus;
            else
                _settingsReturnFocus = null;
        }

        LangZh.IsChecked = Loc.Lang == "zh";
        LangEn.IsChecked = Loc.Lang == "en";
        SyncThemeChecks();
        SyncCloseBehavior();
        AutoStartToggle.IsChecked = _settings.AutoStart;
        SyncLaunchHide();
        SyncMdAssoc();
        SyncHotkeyChecks();
        RefreshHwMonitorScreenList();
        SyncHwMonitorSettingsUi();
        RemoveIntegrationBtn.IsEnabled = !AppPaths.IsSandbox;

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

        FocusSettingsOnOpen();
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (SettingsOverlay.Visibility == Visibility.Visible &&
                !IsDescendantOrOwnedPopup(Keyboard.FocusedElement as DependencyObject, SettingsOverlay))
            {
                FocusSettingsOnOpen();
            }
        }, DispatcherPriority.Input);
    }

    void FocusSettingsOnOpen()
    {
        SettingsOverlay.UpdateLayout();
        if (SettingsCard.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
            return;
        if (OpenPosCombo.Focusable && OpenPosCombo.Focus())
            return;
        SettingsCloseBtn.Focus();
    }

    void CloseSettings()
    {
        FlushPendingHwSettingsSave();
        if (SettingsOverlay.Visibility != Visibility.Visible) return;
        SettingsOverlay.Visibility = Visibility.Collapsed;

        var ret = _settingsReturnFocus;
        _settingsReturnFocus = null;
        if (ret is UIElement ue && ue.IsVisible && ue.Focusable && PresentationSource.FromVisual(ue) != null)
            ue.Focus();
        else if (ret is DependencyObject d && PresentationSource.FromDependencyObject(d) != null)
            Keyboard.Focus(ret);
    }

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

    void SetThemeSystem_Checked(object sender, RoutedEventArgs e) => SwitchTheme(Theme.System);

    void SwitchTheme(string theme)
    {
        if (string.Equals(_settings.Theme, theme, StringComparison.OrdinalIgnoreCase)) return;
        _settings.Theme = theme;
        _settings.Save();
        Theme.Apply(theme);
        SyncThemeChecks();
    }

    void SyncThemeChecks()
    {
        if (SetThemeLight == null) return;
        var mode = _settings.Theme;
        bool isDark = string.Equals(mode, Theme.Dark, StringComparison.OrdinalIgnoreCase);
        bool isSystem = string.Equals(mode, Theme.System, StringComparison.OrdinalIgnoreCase);
        SetThemeLight.IsChecked = !isDark && !isSystem;
        SetThemeDark.IsChecked = isDark;
        if (SetThemeSystem != null)
            SetThemeSystem.IsChecked = isSystem;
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
        try
        {
            SystemIntegration.ApplyMdAssociation(on);
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.ApplyMdAssociation", ex);
            ShowTrayWarning(Loc.Get("Shell.MdAssocFail"));
        }
    }

    async void RemoveIntegrationBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_removingIntegration || AppPaths.IsSandbox) return;
        _removingIntegration = true;
        try
        {
            if (!await Views.ThemeDialog.ConfirmAsync(
                    Loc.Get("Shell.RemoveIntegrationConfirm"),
                    Loc.Get("Shell.RemoveIntegrationBtn"),
                    danger: true))
                return;

            SystemIntegration.RemoveAllIntegration();
            _settings.AutoStart = false;
            _settings.MdAssociate = false;
            _settings.Save();
            AutoStartToggle.IsChecked = false;
            MdAssocToggle.IsChecked = false;
            await Views.ThemeDialog.AlertAsync(
                Loc.Get("Shell.SystemIntegrationLabel"),
                Loc.Get("Shell.RemoveIntegrationDone"));
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.RemoveIntegration", ex);
            await Views.ThemeDialog.AlertAsync(
                Loc.Get("Shell.SystemIntegrationLabel"),
                Loc.Get("Shell.RemoveIntegrationFail"));
        }
        finally
        {
            _removingIntegration = false;
        }
    }

    // UpdateChecker 失败时已给出具体原因（HTTP 状态码 / 元数据无效 / 网络异常消息），
    // 全部折叠成「无法连接」会误导排障方向，这里按原因类型选择贴切的文案
    internal static string DescribeUpdateFailure(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
            return Loc.Get("Shell.UpdateFailed");
        if (errorMessage.StartsWith("HTTP ", StringComparison.Ordinal))
            return Loc.F("Shell.UpdateHttpStatusFmt", errorMessage);
        if (errorMessage == "Invalid release metadata")
            return Loc.Get("Shell.UpdateBadMetadata");
        // .NET 异常消息几乎都以句号结尾（"A task was canceled." / "连接超时。"）：
        // 去掉末尾句号再代入自带句号的格式串，避免拼出「.。」/「..」；只剩标点时退回通用文案
        var detail = errorMessage.TrimEnd('.', '。', ' ', '\t', '\r', '\n');
        if (detail.Length == 0)
            return Loc.Get("Shell.UpdateFailed");
        return Loc.F("Shell.UpdateFailedDetailFmt", detail);
    }

    async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        CheckUpdateBtn.IsEnabled = false;
        CheckUpdateBtn.Content = Loc.Get("Shell.UpdateChecking");
        try
        {
            var result = await UpdateChecker.CheckLatestAsync(AppVersion, _lifecycleCts.Token);
            if (_lifecycleCts.IsCancellationRequested) return;

            switch (result.Status)
            {
                case UpdateStatus.UpdateAvailable:
                    if (await Views.ThemeDialog.ConfirmAsync(
                            Loc.F("Shell.UpdateAvailableFmt", result.LatestVersion ?? "", result.CurrentVersion),
                            Loc.Get("Shell.UpdateDownload")))
                    {
                        var url = result.ReleaseUrl ?? UpdateChecker.ReleasesPageUrl;
                        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    }
                    break;
                case UpdateStatus.UpToDate:
                    await Views.ThemeDialog.AlertAsync(
                        Loc.Get("Shell.UpdateTitle"),
                        Loc.F("Shell.UpdateUpToDateFmt", result.CurrentVersion));
                    break;
                default:
                    await Views.ThemeDialog.AlertAsync(
                        Loc.Get("Shell.UpdateTitle"),
                        DescribeUpdateFailure(result.ErrorMessage));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.CheckUpdate", ex);
            await Views.ThemeDialog.AlertAsync(
                Loc.Get("Shell.UpdateTitle"),
                DescribeUpdateFailure(ex.Message));
        }
        finally
        {
            _checkingUpdates = false;
            CheckUpdateBtn.IsEnabled = true;
            CheckUpdateBtn.Content = Loc.Get("Shell.UpdateBtn");
        }
    }

    internal void ShowFirstRunGuide()
    {
        if (FirstRunGuideCard == null) return;
        UpdateFirstRunGuideText();
        FirstRunGuideCard.Visibility = Visibility.Visible;
    }

    internal void DismissFirstRunGuide(bool persist = true)
    {
        if (FirstRunGuideCard != null)
            FirstRunGuideCard.Visibility = Visibility.Collapsed;
        if (persist && !_settings.FirstRunGuideShown)
        {
            _settings.FirstRunGuideShown = true;
            _settings.Save();
        }
    }

    void UpdateFirstRunGuideText()
    {
        if (FirstRunTitleTb == null || FirstRunBodyTb == null || FirstRunDismissBtn == null) return;
        FirstRunTitleTb.Text = Loc.Get("Shell.FirstRunTitle");
        FirstRunDismissBtn.Content = Loc.Get("Shell.FirstRunDismiss");
        var hk = _settings.Hotkey;
        FirstRunBodyTb.Text = string.IsNullOrWhiteSpace(hk)
            ? Loc.Get("Shell.FirstRunBodyNoHotkey")
            : Loc.F("Shell.FirstRunBodyFmt", hk);
    }

    void FirstRunDismissBtn_Click(object sender, RoutedEventArgs e) => DismissFirstRunGuide(persist: true);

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

    // ---------- 硬件监控悬浮窗设置 ----------

    const int HwOffsetNudgeStep = 8;

    void ApplyHwMonitorLanguage()
    {
        if (HwMonitorLabelTb == null) return;
        HwMonitorLabelTb.Text = Loc.Get("Shell.HwMonitorSection");
        HwMonitorToggleTb.Text = Loc.Get("Shell.HwMonitorToggle");
        AutomationProperties.SetName(SetHwMonitorCheck, Loc.Get("Shell.HwMonitorSection"));
        HkHwMonitor.RefreshLocale();

        HwMonitorScreenLabelTb.Text = Loc.Get("Shell.HwMonitorScreenLabel");
        AutomationProperties.SetName(SetHwMonitorScreenCombo, Loc.Get("Shell.HwMonitorScreenLabel"));
        RefreshHwMonitorScreenList();

        HwMonitorAnchorLabelTb.Text = Loc.Get("Shell.HwMonitorAnchorLabel");
        SetHwAnchorTopLeft.Content = Loc.Get("Shell.HwMonitorAnchorTopLeft");
        SetHwAnchorTopCenter.Content = Loc.Get("Shell.HwMonitorAnchorTopCenter");
        SetHwAnchorTopRight.Content = Loc.Get("Shell.HwMonitorAnchorTopRight");
        SetHwAnchorBottomLeft.Content = Loc.Get("Shell.HwMonitorAnchorBottomLeft");
        SetHwAnchorBottomCenter.Content = Loc.Get("Shell.HwMonitorAnchorBottomCenter");
        SetHwAnchorBottomRight.Content = Loc.Get("Shell.HwMonitorAnchorBottomRight");
        SetHwAnchorCustom.Content = Loc.Get("Shell.HwMonitorAnchorCustom");

        HwMonitorOffsetLabelTb.Text = Loc.Get("Shell.HwMonitorOffsetLabel");
        HwMonitorOffsetXLabelTb.Text = Loc.Get("Shell.HwMonitorOffsetX");
        HwMonitorOffsetYLabelTb.Text = Loc.Get("Shell.HwMonitorOffsetY");
        SetHwOffsetXDecBtn.ToolTip = Loc.Get("Shell.HwMonitorOffsetDecXTip");
        SetHwOffsetXIncBtn.ToolTip = Loc.Get("Shell.HwMonitorOffsetIncXTip");
        SetHwOffsetYDecBtn.ToolTip = Loc.Get("Shell.HwMonitorOffsetDecYTip");
        SetHwOffsetYIncBtn.ToolTip = Loc.Get("Shell.HwMonitorOffsetIncYTip");
        AutomationProperties.SetName(SetHwOffsetXDecBtn, Loc.Get("Shell.HwMonitorOffsetDecXTip"));
        AutomationProperties.SetName(SetHwOffsetXIncBtn, Loc.Get("Shell.HwMonitorOffsetIncXTip"));
        AutomationProperties.SetName(SetHwOffsetYDecBtn, Loc.Get("Shell.HwMonitorOffsetDecYTip"));
        AutomationProperties.SetName(SetHwOffsetYIncBtn, Loc.Get("Shell.HwMonitorOffsetIncYTip"));
        AutomationProperties.SetName(SetHwOffsetXBox, Loc.Get("Shell.HwMonitorOffsetX"));
        AutomationProperties.SetName(SetHwOffsetYBox, Loc.Get("Shell.HwMonitorOffsetY"));

        HwMonitorOpacityLabelTb.Text = Loc.Get("Shell.HwMonitorOpacityLabel");
        AutomationProperties.SetName(SetHwOpacitySlider, Loc.Get("Shell.HwMonitorOpacityLabel"));

        HwMonitorLayoutLabelTb.Text = Loc.Get("Shell.HwMonitorLayoutLabel");
        SetHwLayoutHoriz.Content = Loc.Get("Shell.HwMonitorLayoutHoriz");
        SetHwLayoutVert.Content = Loc.Get("Shell.HwMonitorLayoutVert");

        HwMonitorIntervalLabelTb.Text = Loc.Get("Shell.HwMonitorIntervalLabel");
        SetHwInterval1000.Content = Loc.Get("Shell.HwMonitorInterval1s");
        SetHwInterval1500.Content = Loc.Get("Shell.HwMonitorInterval1500ms");
        SetHwInterval2000.Content = Loc.Get("Shell.HwMonitorInterval2s");
        SetHwInterval3000.Content = Loc.Get("Shell.HwMonitorInterval3s");

        SyncHwMonitorSettingsUi();
    }

    internal void SyncHwMonitorSettingsUi()
    {
        if (SetHwMonitorCheck == null) return;
        _hwUiSyncing = true;
        try
        {
            SetHwMonitorCheck.IsChecked = _settings.HwMonitorEnabled;
            SelectHwMonitorScreenByDevice(_settings.HwMonitorDevice);

            var anchor = _settings.HwMonitorAnchor;
            bool isTopLeft = string.Equals(anchor, "top-left", StringComparison.OrdinalIgnoreCase);
            bool isTopCenter = string.Equals(anchor, "top-center", StringComparison.OrdinalIgnoreCase);
            bool isBottomLeft = string.Equals(anchor, "bottom-left", StringComparison.OrdinalIgnoreCase);
            bool isBottomCenter = string.Equals(anchor, "bottom-center", StringComparison.OrdinalIgnoreCase);
            bool isBottomRight = string.Equals(anchor, "bottom-right", StringComparison.OrdinalIgnoreCase);
            bool isCustom = string.Equals(anchor, "custom", StringComparison.OrdinalIgnoreCase);
            bool isTopRight = !(isTopLeft || isTopCenter || isBottomLeft || isBottomCenter || isBottomRight || isCustom);

            SetHwAnchorTopLeft.IsChecked = isTopLeft;
            SetHwAnchorTopCenter.IsChecked = isTopCenter;
            SetHwAnchorTopRight.IsChecked = isTopRight;
            SetHwAnchorBottomLeft.IsChecked = isBottomLeft;
            SetHwAnchorBottomCenter.IsChecked = isBottomCenter;
            SetHwAnchorBottomRight.IsChecked = isBottomRight;
            SetHwAnchorCustom.IsChecked = isCustom;

            SetHwOffsetXBox.Text = _settings.HwMonitorOffsetX.ToString(CultureInfo.InvariantCulture);
            SetHwOffsetYBox.Text = _settings.HwMonitorOffsetY.ToString(CultureInfo.InvariantCulture);

            double safeOpacity = double.IsFinite(_settings.HwMonitorOpacity) ? _settings.HwMonitorOpacity : 0.72;
            int pct = Math.Clamp((int)Math.Round(safeOpacity * 100.0), 0, 95);
            SetHwOpacitySlider.Value = pct;
            SetHwOpacityValueTb.Text = $"{pct}%";

            bool isVert = string.Equals(_settings.HwMonitorLayout, "vertical", StringComparison.OrdinalIgnoreCase);
            SetHwLayoutHoriz.IsChecked = !isVert;
            SetHwLayoutVert.IsChecked = isVert;

            int interval = _settings.HwMonitorIntervalMs;
            SetHwInterval1000.IsChecked = interval == 1000;
            SetHwInterval1500.IsChecked = interval == 1500;
            SetHwInterval2000.IsChecked = interval == 2000;
            SetHwInterval3000.IsChecked = interval == 3000;

            RefreshHwMonitorSensorStatusText();
        }
        finally
        {
            _hwUiSyncing = false;
        }
    }

    void SetHwMonitorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_hwUiSyncing || SetHwMonitorCheck?.IsChecked == null) return;
        SetHwMonitorEnabled(SetHwMonitorCheck.IsChecked == true);
    }

    void SetHwMonitorScreenCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_hwUiSyncing || SetHwMonitorScreenCombo?.SelectedItem is not ComboBoxItem item) return;
        var device = item.Tag as string ?? "";
        if (string.Equals(_settings.HwMonitorDevice, device, StringComparison.OrdinalIgnoreCase)) return;
        _settings.HwMonitorDevice = device;
        SaveHwSettingsNow();
        if (_hwDisconnectedScreenItem != null && !ReferenceEquals(item, _hwDisconnectedScreenItem))
        {
            _hwUiSyncing = true;
            try
            {
                SetHwMonitorScreenCombo.Items.Remove(_hwDisconnectedScreenItem);
                _hwDisconnectedScreenItem = null;
            }
            finally
            {
                _hwUiSyncing = false;
            }
        }
        SyncHwMonitorFromSettings();
    }

    void SetHwAnchor_Checked(object sender, RoutedEventArgs e)
    {
        if (_hwUiSyncing || sender is not RadioButton rb || rb.Tag is not string anchor) return;
        if (string.Equals(_settings.HwMonitorAnchor, anchor, StringComparison.OrdinalIgnoreCase)) return;
        _settings.HwMonitorAnchor = anchor;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }

    void SetHwOffsetXBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_hwUiSyncing || SetHwOffsetXBox == null) return;
        if (!int.TryParse(SetHwOffsetXBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw))
            return;
        int clamped = Math.Clamp(raw, -4000, 4000);
        if (_settings.HwMonitorOffsetX == clamped) return;
        _settings.HwMonitorOffsetX = clamped;
        ScheduleHwSettingsSave();
        SyncHwMonitorFromSettings();
    }

    void SetHwOffsetYBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_hwUiSyncing || SetHwOffsetYBox == null) return;
        if (!int.TryParse(SetHwOffsetYBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw))
            return;
        int clamped = Math.Clamp(raw, -4000, 4000);
        if (_settings.HwMonitorOffsetY == clamped) return;
        _settings.HwMonitorOffsetY = clamped;
        ScheduleHwSettingsSave();
        SyncHwMonitorFromSettings();
    }

    void SetHwOffsetBox_LostFocus(object sender, RoutedEventArgs e)
    {
        NormalizeHwOffsetBoxes();
        FlushPendingHwSettingsSave();
    }

    void SetHwOffsetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NormalizeHwOffsetBoxes();
            FlushPendingHwSettingsSave();
            e.Handled = true;
        }
    }

    void NormalizeHwOffsetBoxes()
    {
        if (SetHwOffsetXBox == null || SetHwOffsetYBox == null) return;
        _hwUiSyncing = true;
        try
        {
            SetHwOffsetXBox.Text = _settings.HwMonitorOffsetX.ToString(CultureInfo.InvariantCulture);
            SetHwOffsetYBox.Text = _settings.HwMonitorOffsetY.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _hwUiSyncing = false;
        }
    }

    void SetHwOffsetXDecBtn_Click(object sender, RoutedEventArgs e) => NudgeHwOffset(-HwOffsetNudgeStep, 0);

    void SetHwOffsetXIncBtn_Click(object sender, RoutedEventArgs e) => NudgeHwOffset(HwOffsetNudgeStep, 0);

    void SetHwOffsetYDecBtn_Click(object sender, RoutedEventArgs e) => NudgeHwOffset(0, -HwOffsetNudgeStep);

    void SetHwOffsetYIncBtn_Click(object sender, RoutedEventArgs e) => NudgeHwOffset(0, HwOffsetNudgeStep);

    void NudgeHwOffset(int dx, int dy)
    {
        int nextX = Math.Clamp(_settings.HwMonitorOffsetX + dx, -4000, 4000);
        int nextY = Math.Clamp(_settings.HwMonitorOffsetY + dy, -4000, 4000);
        bool changed = nextX != _settings.HwMonitorOffsetX || nextY != _settings.HwMonitorOffsetY;
        _settings.HwMonitorOffsetX = nextX;
        _settings.HwMonitorOffsetY = nextY;
        NormalizeHwOffsetBoxes();
        if (!changed) return;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }

    void SetHwOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_hwUiSyncing || SetHwOpacitySlider == null || SetHwOpacityValueTb == null) return;
        int pct = Math.Clamp((int)Math.Round(e.NewValue), 0, 95);
        double opacity = pct / 100.0;
        SetHwOpacityValueTb.Text = $"{pct}%";
        if (Math.Abs(_settings.HwMonitorOpacity - opacity) < 0.0001) return;
        _settings.HwMonitorOpacity = opacity;
        if (_hwMonitorWindow != null)
            _hwMonitorWindow.SetBackgroundOpacity(opacity);
        else if (_settings.HwMonitorEnabled)
            SyncHwMonitorFromSettings();
        ScheduleHwSettingsSave();
    }

    void SetHwOpacitySlider_DragCompleted(object sender, DragCompletedEventArgs e) =>
        FlushPendingHwSettingsSave();

    void SetHwLayout_Checked(object sender, RoutedEventArgs e)
    {
        if (_hwUiSyncing) return;
        var layout = SetHwLayoutVert?.IsChecked == true ? "vertical" : "horizontal";
        if (string.Equals(_settings.HwMonitorLayout, layout, StringComparison.OrdinalIgnoreCase)) return;
        _settings.HwMonitorLayout = layout;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }

    void SetHwInterval_Checked(object sender, RoutedEventArgs e)
    {
        if (_hwUiSyncing || sender is not RadioButton rb) return;
        if (rb.Tag is not string raw || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return;
        int clamped = Math.Clamp(parsed, 500, 10000);
        if (_settings.HwMonitorIntervalMs == clamped) return;
        _settings.HwMonitorIntervalMs = clamped;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }
}
