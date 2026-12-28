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
    public const double SettingsCompactThresholdWidth = 560.0;

    long _settingsShownAt;     // 设置浮层独立计时
    AppSettings _settings = new();
    bool _posComboReady;
    bool _accentUiSyncing;
    bool _suppressSettingsNavScrollSync;
    IInputElement? _settingsReturnFocus;
    bool _checkingUpdates;
    bool _removingIntegration;

    internal bool IsSettingsCompactMode { get; private set; }

    void SyncCloseBehavior()
    {
        if (CloseTrayRadio == null) return;
        CloseTrayRadio.IsChecked = _settings.MinimizeToTray;
        CloseExitRadio.IsChecked = !_settings.MinimizeToTray;
    }

    // ---------- 开机自启 ----------

    bool SetAutoStart(bool on)
    {
        try
        {
            SystemIntegration.SetAutoStart(on);
            if (!AppPaths.IsSandbox && SystemIntegration.IsAutoStartRegistered() != on)
                throw new InvalidOperationException("Autostart registration did not match the requested value.");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.SetAutoStart", ex);
            ShowTrayWarning(Loc.Get("SettingsTitle"), Loc.Get("Shell.AutoStartFail"));
            return false;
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

        // 设置中心导航与分组标题
        SettingsTitleTb.Text = Loc.Get("SettingsTitle");
        var catGeneral = Loc.Get("Shell.SettingsCatGeneral");
        var catHotkeys = Loc.Get("Shell.SettingsCatHotkeys");
        var catHw = Loc.Get("Shell.SettingsCatHw");
        var catData = Loc.Get("Shell.SettingsCatData");
        SettingsNavGeneralTb.Text = catGeneral;
        SettingsNavHotkeysTb.Text = catHotkeys;
        SettingsNavHwTb.Text = catHw;
        SettingsNavDataTb.Text = catData;
        AutomationProperties.SetName(SettingsNavGeneralBtn, catGeneral);
        AutomationProperties.SetName(SettingsNavHotkeysBtn, catHotkeys);
        AutomationProperties.SetName(SettingsNavHwBtn, catHw);
        AutomationProperties.SetName(SettingsNavDataBtn, catData);
        SettingsSecGeneralTitleTb.Text = catGeneral;
        SettingsSecHotkeysTitleTb.Text = catHotkeys;
        SettingsSecHwTitleTb.Text = catHw;
        SettingsSecDataTitleTb.Text = catData;

        LangLabelTb.Text = Loc.Get("LangLabel");
        LangHintTb.Text = Loc.Get("Shell.LangHint");
        ThemeLabelTb.Text = Loc.Get("ThemeLabel");
        ThemeHintTb.Text = Loc.Get("Shell.ThemeHint");
        SetThemeLight.Content = Loc.Get("ThemeLight");
        SetThemeDark.Content = Loc.Get("ThemeDark");
        SetThemeSystem.Content = Loc.Get("Shell.ThemeSystem");

        AccentLabelTb.Text = Loc.Get("Shell.AccentLabel");
        AccentHintTb.Text = Loc.Get("Shell.AccentHint");
        SetAccentSystemTb.Text = Loc.Get("Shell.AccentSystem");
        SetAccentBlueTb.Text = Loc.Get("Shell.AccentBlue");
        SetAccentEmeraldTb.Text = Loc.Get("Shell.AccentEmerald");
        SetAccentVioletTb.Text = Loc.Get("Shell.AccentViolet");
        SetAccentAmberTb.Text = Loc.Get("Shell.AccentAmber");
        AutomationProperties.SetName(SetAccentSystem, Loc.Get("Shell.AccentSystem"));
        AutomationProperties.SetName(SetAccentBlue, Loc.Get("Shell.AccentBlue"));
        AutomationProperties.SetName(SetAccentEmerald, Loc.Get("Shell.AccentEmerald"));
        AutomationProperties.SetName(SetAccentViolet, Loc.Get("Shell.AccentViolet"));
        AutomationProperties.SetName(SetAccentAmber, Loc.Get("Shell.AccentAmber"));

        CloseBehaviorLabelTb.Text = Loc.Get("CloseBehaviorLabel");
        CloseBehaviorHintTb.Text = Loc.Get("Shell.CloseBehaviorHint");
        CloseTrayRadio.Content = Loc.Get("MinimizeToTray");
        CloseExitRadio.Content = Loc.Get("ExitDirectly");
        AutoStartLabelTb.Text = Loc.Get("AutoStartLabel");
        AutoStartHintTb.Text = Loc.Get("AutoStartHint");
        OpenPosLabelTb.Text = Loc.Get("OpenPosLabel");
        OpenPosHintTb.Text = Loc.Get("Shell.OpenPosHint");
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
        HkSearch.RefreshLocale();
        HkCapture.RefreshLocale();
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
        SettingsAboutTitleTb.Text = Loc.Get("Shell.AboutCardTitle");
        SettingsAboutTb.Text = AppPaths.IsPortable
            ? Loc.F("AboutFmt", AppVersion) + " · " + Loc.Get("Shell.PortableBadge")
            : Loc.F("AboutFmt", AppVersion);
        CheckUpdateBtn.Content = Loc.Get(_checkingUpdates ? "Update.Cancel" : "Shell.UpdateBtn");
        RenderProbe();
        RenderRoutes();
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
        SyncAccentChecks();
        SyncAccentSwatchColors();

        _launchView?.RefreshLocale();

        UpdateCloseTooltip();
        UpdateHotkeyPill();

        ApplyTodoLanguage();
    }

    // ---------- Win11 双栏设置中心 ----------

    void FindSettings_Click(object sender,RoutedEventArgs e)=>OpenToolbox("FindSetting");
    internal void VisitSetting(string scope)
    {
        if(Presenting||!CanCapture)return;
        ShowFromTray();
        if(scope=="look"){ShowAppearance();return;}
        ShowSettings();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,new Action(()=>{
            if(!CanCapture)return;
            switch(scope){
                case "keys":ScrollToSettingsSection(SettingsSecHotkeys,SettingsNavHotkeysBtn);break;
                case "hw":ScrollToSettingsSection(SettingsSecHw,SettingsNavHwBtn);break;
                case "data":ScrollToSettingsSection(SettingsSecData,SettingsNavDataBtn);break;
                default:ScrollToSettingsSection(SettingsSecGeneral,SettingsNavGeneralBtn);break;
            }
        }));
    }

    void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsOverlay.Visibility == Visibility.Visible)
            CloseSettings();
        else
            ShowSettings();
    }

    internal void UpdateSettingsResponsiveLayout()
    {
        if (SettingsBodyGrid == null || SettingsNavContainer == null ||
            SettingsNavPanel == null || SettingsScrollViewer == null || SettingsLeftNavCol == null)
            return;

        bool compact = GetEffectiveWindowWidth() < SettingsCompactThresholdWidth;
        IsSettingsCompactMode = compact;

        if (compact)
        {
            SettingsLeftNavCol.Width = new GridLength(0);
            Grid.SetRow(SettingsNavContainer, 0);
            Grid.SetColumn(SettingsNavContainer, 0);
            Grid.SetColumnSpan(SettingsNavContainer, 2);
            SettingsNavContainer.Margin = new Thickness(0, 0, 8, 8);
            SettingsNavPanel.Orientation = Orientation.Horizontal;

            Grid.SetRow(SettingsScrollViewer, 1);
            Grid.SetColumn(SettingsScrollViewer, 0);
            Grid.SetColumnSpan(SettingsScrollViewer, 2);
        }
        else
        {
            SettingsLeftNavCol.Width = new GridLength(156);
            Grid.SetRow(SettingsNavContainer, 1);
            Grid.SetColumn(SettingsNavContainer, 0);
            Grid.SetColumnSpan(SettingsNavContainer, 1);
            SettingsNavContainer.Margin = new Thickness(0, 2, 12, 12);
            SettingsNavPanel.Orientation = Orientation.Vertical;

            Grid.SetRow(SettingsScrollViewer, 1);
            Grid.SetColumn(SettingsScrollViewer, 1);
            Grid.SetColumnSpan(SettingsScrollViewer, 1);
        }
    }

    void ShowSettings()
    {
        if (MoveOverlay?.Visibility == Visibility.Visible)
            CloseMoveOverlay();
        if (DetailOverlay?.Visibility == Visibility.Visible)
            CloseDetail();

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
        SyncAccentChecks();
        SyncAccentSwatchColors();
        SyncCloseBehavior();
        AutoStartToggle.IsChecked = _settings.AutoStart;
        AutoUpdateToggle.IsChecked = _settings.AutoCheckUpdates;
        LowPowerToggle.IsChecked = _settings.LowPowerMode;
        MiniSearchToggle.IsChecked = _settings.CompactGlobalSearch;
        CompactTasksToggle.IsChecked = _settings.CompactTasks;
        UpdateMirrorsToggle.IsChecked = _settings.UseUpdateMirrors;
        SyncLaunchHide();
        SyncMdAssoc();
        SyncHotkeyChecks();
        RefreshHwMonitorScreenList();
        SyncHwMonitorSettingsUi();
        RemoveIntegrationBtn.IsEnabled = !AppPaths.IsSandbox;

        // 焦点铁律：全部 4 个分组始终保持 Visible，绝不折叠任意分组
        SettingsSecGeneral.Visibility = Visibility.Visible;
        SettingsSecHotkeys.Visibility = Visibility.Visible;
        SettingsSecHw.Visibility = Visibility.Visible;
        SettingsSecData.Visibility = Visibility.Visible;

        UpdateSettingsResponsiveLayout();
        ApplyWindowBackdrop();

        SettingsOverlay.Visibility = Visibility.Visible;
        _settingsShownAt = Environment.TickCount64;
        SettingsCard.Opacity = 1;
        SettingsSlide.Y = 0;
        SettingsCard.BeginAnimation(UIElement.OpacityProperty, Motion.Enabled ? Motion.Transition(0, 1, 140) : null);
        SettingsSlide.BeginAnimation(TranslateTransform.YProperty, Motion.Enabled ? Motion.Transition(8, 0, 160) : null);

        UpdateActiveSettingsCategoryFromScroll();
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
        SetHwMonitorDragUnlock(false);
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

    void SettingsCloseBtn_Click(object sender, RoutedEventArgs e) => CloseSettings();

    void SettingsNavGeneralBtn_Click(object sender, RoutedEventArgs e) =>
        ScrollToSettingsSection(SettingsSecGeneral, SettingsNavGeneralBtn);

    void SettingsNavHotkeysBtn_Click(object sender, RoutedEventArgs e) =>
        ScrollToSettingsSection(SettingsSecHotkeys, SettingsNavHotkeysBtn);

    void SettingsNavHwBtn_Click(object sender, RoutedEventArgs e) =>
        ScrollToSettingsSection(SettingsSecHw, SettingsNavHwBtn);

    void SettingsNavDataBtn_Click(object sender, RoutedEventArgs e) =>
        ScrollToSettingsSection(SettingsSecData, SettingsNavDataBtn);

    internal void ScrollToSettingsSection(FrameworkElement section, RadioButton navBtn)
    {
        if (SettingsScrollViewer == null || SettingsSectionsStack == null || section == null)
            return;

        SettingsScrollViewer.UpdateLayout();
        double targetY = 0;
        try
        {
            targetY = section.TranslatePoint(new Point(0, 0), SettingsSectionsStack).Y;
        }
        catch
        {
            targetY = 0;
        }

        _suppressSettingsNavScrollSync = true;
        try
        {
            SettingsScrollViewer.ScrollToVerticalOffset(Math.Max(0, targetY - 2));
            if (navBtn != null)
                navBtn.IsChecked = true;
        }
        finally
        {
            _suppressSettingsNavScrollSync = false;
        }
    }

    void SettingsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_suppressSettingsNavScrollSync || SettingsOverlay?.Visibility != Visibility.Visible)
            return;
        if (Math.Abs(e.VerticalChange) < 0.01 && Math.Abs(e.ViewportHeightChange) < 0.01)
            return;
        UpdateActiveSettingsCategoryFromScroll();
    }

    internal void UpdateActiveSettingsCategoryFromScroll()
    {
        if (SettingsScrollViewer == null || SettingsSectionsStack == null)
            return;

        double offset = SettingsScrollViewer.VerticalOffset;
        double scrollable = SettingsScrollViewer.ScrollableHeight;

        RadioButton targetBtn;
        if (scrollable > 0 && offset >= scrollable - 6)
        {
            targetBtn = SettingsNavDataBtn;
        }
        else
        {
            double probe = offset + 32;
            double hotkeysY = GetSectionOffsetInSettings(SettingsSecHotkeys);
            double hwY = GetSectionOffsetInSettings(SettingsSecHw);
            double dataY = GetSectionOffsetInSettings(SettingsSecData);

            if (probe >= dataY)
                targetBtn = SettingsNavDataBtn;
            else if (probe >= hwY)
                targetBtn = SettingsNavHwBtn;
            else if (probe >= hotkeysY)
                targetBtn = SettingsNavHotkeysBtn;
            else
                targetBtn = SettingsNavGeneralBtn;
        }

        if (targetBtn != null && targetBtn.IsChecked != true)
            targetBtn.IsChecked = true;
    }

    double GetSectionOffsetInSettings(FrameworkElement section)
    {
        try
        {
            return section.TranslatePoint(new Point(0, 0), SettingsSectionsStack).Y;
        }
        catch
        {
            return double.MaxValue;
        }
    }

    void LangZh_Checked(object sender, RoutedEventArgs e) => SwitchLanguage("zh");

    void LangEn_Checked(object sender, RoutedEventArgs e) => SwitchLanguage("en");

    void SetThemeLight_Checked(object sender, RoutedEventArgs e) => SwitchTheme(Theme.Light);

    void SetThemeDark_Checked(object sender, RoutedEventArgs e) => SwitchTheme(Theme.Dark);

    void SetThemeSystem_Checked(object sender, RoutedEventArgs e) => SwitchTheme(Theme.System);

    void SetAccent_Checked(object sender, RoutedEventArgs e)
    {
        if (_accentUiSyncing || sender is not RadioButton { Tag: string accent })
            return;
        SwitchAccentColor(accent);
    }

    void CustomAccent_Click(object sender, RoutedEventArgs e)
    {
        var normalized = AppSettings.NormalizeAccentColor(CustomAccentText.Text);
        CustomAccentHint.Visibility = normalized.StartsWith('#') ? Visibility.Collapsed : Visibility.Visible;
        if (normalized.StartsWith('#')) SwitchAccentColor(normalized);
    }

    void MiniSearch_Click(object sender, RoutedEventArgs e)
    {
        _settings.CompactGlobalSearch = MiniSearchToggle.IsChecked == true;
        _settings.Save();
    }

    void AppearanceSettings_Click(object sender, RoutedEventArgs e) => ShowAppearance();

    internal void ShowAppearance()
    {
        if (!IsEnabled || Views.ThemeDialog.IsOpen || _shutdown.IsClosingCommitted) return;
        var dialog = new Views.AppearanceWindow(this) { Owner = this };
        dialog.ShowDialog();
        if (!_shutdown.IsClosingCommitted)
        {
            SyncThemeChecks();
            SyncAccentChecks();
            SyncAccentSwatchColors();
            ApplyWindowBackdrop();
        }
    }

    internal void PreviewAppearance(AppearancePreferences look)
    {
        ApplyRowLayout(look);
        _launchView?.ApplyAppearance(look);
        _mdView?.ApplyReadingAppearance(look);
    }

    void DisplayPreferences_Click(object sender, RoutedEventArgs e)
    {
        _settings.LowPowerMode = LowPowerToggle.IsChecked == true;
        Application.Current.Resources["DisableDecoration"] = _settings.LowPowerMode || SystemParameters.HighContrast;
        Theme.ApplyAppearance(_settings.Appearance, _settings.LowPowerMode, _settings.Theme, _settings.AccentColor);
        UpdateDetailDrawerShadow();
        if (_settings.LowPowerMode) ClearSearchCache();
        foreach (Window window in Application.Current.Windows)
        {
            if (window is Views.ToolWindowBase tool) tool.RefreshChrome();
            else if (window is Views.HardwareMonitorWindow monitor) monitor.RefreshDecoration();
        }
        _settings.CompactTasks = CompactTasksToggle.IsChecked == true;
        ApplyTrendPreference();
        _settings.Save();
        _launchView?.RefreshProject();
        ApplyWindowBackdrop();
        ApplyTaskDensity();
        UpdateStats();
    }

    AppearancePreferences? _previewDensity;
    (bool Flat, bool Small, bool Compact, bool Scenery)? _density;

    void ApplyTaskDensity() => ApplyRowLayout(_settings.Appearance);

    void ApplyRowLayout(AppearancePreferences look)
    {
        _previewDensity = look;
        var small = look.Adaptive && ActualHeight is > 0 and < 615;
        bool flat = look.SimpleTasks || small;
        if (_density == (flat, small, _settings.CompactTasks, look.Scenery)) return;
        _density = (flat, small, _settings.CompactTasks, look.Scenery);
        Resources["TaskRowFormat"] = flat ? "flat" : "card";
        Resources["TaskRowGap"] = new Thickness(0, 0, 0, flat ? 0 : 6);
        Resources["TodoPadding"] = flat ? new Thickness(5, _settings.CompactTasks || small ? 3 : 6, 5, _settings.CompactTasks || small ? 3 : 6)
            : _settings.CompactTasks ? new Thickness(9, 3, 9, 3) : new Thickness(11, 8, 11, 8);
        FocusBody.Margin = flat ? new Thickness(10, 4, 10, 4) : new Thickness(13, 10, 13, 10);
        DialHost.Height = DialHost.Width = flat ? 38 : 52;
        FocusWaves.Height = flat ? 22 : 40;
        FocusRatio.FontSize = flat ? 10 : 12;
        DialHost.Visibility=small?Visibility.Collapsed:Visibility.Visible;
        FocusMetaColumn.Width = small ? GridLength.Auto : new GridLength(1,GridUnitType.Star);
        FocusMetaColumn.MaxWidth = small ? 105 : double.PositiveInfinity;
        FocusTitleColumn.Width = small ? new GridLength(1,GridUnitType.Star) : new GridLength(0);
        FocusMeta.Margin = small ? new Thickness(0,0,8,0) : new Thickness(0);
        Grid.SetRow(FocusDetails,small ? 0 : 1);
        Grid.SetColumn(FocusDetails,small ? 1 : 0);
        FocusDetails.Padding = new Thickness(0,small ? 0 : 2,0,0);
        UpdateStrip();
        FocusTaskTitle.FontSize = flat ? 13 : 15;
        FocusCard.Margin = new Thickness(0, 0, 0, flat ? 5 : 10);
        ListToolbar.Margin = new Thickness(20, 0, 20, small ? 4 : 10);
        if (IsLoaded) RenderFocus();
    }

    void CompletePulse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { IsChecked: true } box) Motion.Pulse(box);
    }

    void NavIndicator_Click(object sender, RoutedEventArgs e)
    {
        if (!Motion.Enabled || sender is not Control c ||
            c.Template.FindName("ActivePill", c) is not UIElement { IsVisible: true } pill) return;
        var scale = new ScaleTransform();
        pill.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.Transition(.35, 1, 140));
    }

    void SwitchTheme(string theme)
    {
        if (string.Equals(_settings.Theme, theme, StringComparison.OrdinalIgnoreCase)) return;
        _settings.Theme = theme;
        _settings.Save();
        Theme.Apply(theme, _settings.AccentColor);
        ApplyWindowBackdrop();
        SyncThemeChecks();
        SyncAccentSwatchColors();
    }

    internal void SwitchAccentColor(string accent)
    {
        var normalized = AppSettings.NormalizeAccentColor(accent);
        bool changed = !string.Equals(_settings.AccentColor, normalized, StringComparison.OrdinalIgnoreCase);
        _settings.AccentColor = normalized;
        if (changed)
            _settings.Save();
        Theme.Apply(_settings.Theme, _settings.AccentColor);
        ApplyWindowBackdrop();
        SyncAccentChecks();
        SyncAccentSwatchColors();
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

    internal void SyncAccentChecks()
    {
        if (SetAccentBlue == null) return;
        bool prev = _accentUiSyncing;
        _accentUiSyncing = true;
        try
        {
            var accent = AppSettings.NormalizeAccentColor(_settings.AccentColor);
            SetAccentSystem.IsChecked = accent == Theme.AccentSystem;
            SetAccentBlue.IsChecked = accent == Theme.AccentBlue;
            SetAccentEmerald.IsChecked = accent == Theme.AccentEmerald;
            SetAccentViolet.IsChecked = accent == Theme.AccentViolet;
            SetAccentAmber.IsChecked = accent == Theme.AccentAmber;
            SetAccentAurora.IsChecked = accent == Theme.AccentAurora;
            SetAccentForest.IsChecked = accent == Theme.AccentForest;
            SetAccentGraphite.IsChecked = accent == Theme.AccentGraphite;
            CustomAccentText.Text = accent.StartsWith('#') ? accent : Theme.GetAccentPreviewColor(accent).ToString().Remove(1, 2);
            CustomAccentHint.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _accentUiSyncing = prev;
        }
    }

    internal void SyncAccentSwatchColors()
    {
        if (AccentDotBlue == null) return;
        static SolidColorBrush MakeFrozen(System.Windows.Media.Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        AccentDotSystem.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentSystem));
        AccentDotBlue.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentBlue));
        AccentDotEmerald.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentEmerald));
        AccentDotViolet.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentViolet));
        AccentDotAmber.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentAmber));
        AccentDotAurora.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentAurora));
        AccentDotForest.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentForest));
        AccentDotGraphite.Fill = MakeFrozen(Theme.GetAccentPreviewColor(Theme.AccentGraphite));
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
        if (!SetAutoStart(on))
        {
            AutoStartToggle.IsChecked = _settings.AutoStart;
            return;
        }
        _settings.AutoStart = on;
        _settings.Save();
    }

    // ---------- MD 文件关联 ----------

    void MdAssocToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (MdAssocToggle.IsChecked == null) return;
        var on = MdAssocToggle.IsChecked == true;
        if (_settings.MdAssociate == on) return;
        if (on) _settings.RegisterOpenWith = true;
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
            _settings.RegisterOpenWith = false;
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
        if (errorMessage == UpdateChecker.ConflictingFeeds)
            return Loc.Get("Route.Disagree");
        // .NET 异常消息几乎都以句号结尾（"A task was canceled." / "连接超时。"）：
        // 去掉末尾句号再代入自带句号的格式串，避免拼出「.。」/「..」；只剩标点时退回通用文案
        var detail = errorMessage.TrimEnd('.', '。', ' ', '\t', '\r', '\n');
        if (detail.Length == 0)
            return Loc.Get("Shell.UpdateFailed");
        return Loc.F("Shell.UpdateFailedDetailFmt", detail);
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
        LaunchHistoryToggle.IsChecked = AppSettings.Current.RecentLaunchesEnabled;
        ClearLaunchHistory.IsEnabled = AppSettings.Current.LaunchVisits.Count > 0 || AppSettings.Current.ProjectPlaces.Count > 0;
    }

    void LaunchHistoryToggle_Changed(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Current;
        bool enabled = LaunchHistoryToggle.IsChecked == true;
        if (!IsLoaded || settings.RecentLaunchesEnabled == enabled) return;
        settings.RecentLaunchesEnabled = enabled;
        if (!enabled) settings.ProjectPlaces.Clear();
        settings.Save();
        _launchView?.RefreshLaunchHistory();
    }

    async void ClearLaunchHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!await Views.LaunchToolView.ConfirmClearHistoryAsync()) return;
        _launchView?.RefreshLaunchHistory();
        SyncLaunchHide();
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

        HwMonitorFontSizeLabelTb.Text = Loc.Get("Shell.HwMonitorFontSizeLabel");
        AutomationProperties.SetName(SetHwFontSizeSlider, Loc.Get("Shell.HwMonitorFontSizeLabel"));

        HwMonitorMetricsLabelTb.Text = Loc.Get("Shell.HwMonitorMetricsLabel");
        SetHwShowCpu.Content = Loc.Get("Shell.HwMonitorMetricCpu");
        SetHwShowGpu.Content = Loc.Get("Shell.HwMonitorMetricGpu");
        SetHwShowRam.Content = Loc.Get("Shell.HwMonitorMetricRam");
        SetHwShowVram.Content = Loc.Get("Shell.HwMonitorMetricVram");
        SetHwShowNet.Content = Loc.Get("Shell.HwMonitorMetricNet");
        SetHwShowDisk.Content = Loc.Get("Shell.HwMonitorMetricDisk");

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
        bool prevSyncing = _hwUiSyncing;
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

            double safeFontSize = double.IsFinite(_settings.HwMonitorFontSize) && _settings.HwMonitorFontSize > 0
                ? Math.Clamp(Math.Round(_settings.HwMonitorFontSize), 9.0, 22.0)
                : 12.0;
            SetHwFontSizeSlider.Value = safeFontSize;
            SetHwFontSizeValueText.Text = $"{(int)safeFontSize} pt";

            bool showCpu = _settings.HwMonitorShowCpu;
            bool showGpu = _settings.HwMonitorShowGpu;
            bool showRam = _settings.HwMonitorShowRam;
            bool showVram = _settings.HwMonitorShowVram;
            bool showNet = _settings.HwMonitorShowNet;
            bool showDisk = _settings.HwMonitorShowDisk;
            if (!showCpu && !showGpu && !showRam && !showVram && !showNet && !showDisk)
                showCpu = true;

            SetHwShowCpu.IsChecked = showCpu;
            SetHwShowGpu.IsChecked = showGpu;
            SetHwShowRam.IsChecked = showRam;
            SetHwShowVram.IsChecked = showVram;
            SetHwShowNet.IsChecked = showNet;
            SetHwShowDisk.IsChecked = showDisk;
            ApplyTrendPreference();

            bool isVert = string.Equals(_settings.HwMonitorLayout, "vertical", StringComparison.OrdinalIgnoreCase);
            SetHwLayoutHoriz.IsChecked = !isVert;
            SetHwLayoutVert.IsChecked = isVert;

            int interval = _settings.HwMonitorIntervalMs;
            SetHwInterval1000.IsChecked = interval == 1000;
            SetHwInterval1500.IsChecked = interval == 1500;
            SetHwInterval2000.IsChecked = interval == 2000;
            SetHwInterval3000.IsChecked = interval == 3000;

            UpdateHwMonitorDragUnlockUi();
            RefreshHwMonitorSensorStatusText();
        }
        finally
        {
            _hwUiSyncing = prevSyncing;
        }
    }

    void SetHwMonitorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || SetHwMonitorCheck?.IsChecked == null) return;
        SetHwMonitorEnabled(SetHwMonitorCheck.IsChecked == true);
    }

    void SetHwMonitorScreenCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || SetHwMonitorScreenCombo?.SelectedItem is not ComboBoxItem item) return;
        var device = item.Tag as string ?? "";
        if (string.Equals(_settings.HwMonitorDevice, device, StringComparison.OrdinalIgnoreCase)) return;
        _settings.HwMonitorDevice = device;
        SaveHwSettingsNow();
        if (_hwDisconnectedScreenItem != null && !ReferenceEquals(item, _hwDisconnectedScreenItem))
        {
            bool prevSyncing = _hwUiSyncing;
            _hwUiSyncing = true;
            try
            {
                SetHwMonitorScreenCombo.Items.Remove(_hwDisconnectedScreenItem);
                _hwDisconnectedScreenItem = null;
            }
            finally
            {
                _hwUiSyncing = prevSyncing;
            }
        }
        SyncHwMonitorFromSettings();
    }

    void SetHwAnchor_Checked(object sender, RoutedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || sender is not RadioButton rb || rb.Tag is not string anchor) return;
        if (string.Equals(_settings.HwMonitorAnchor, anchor, StringComparison.OrdinalIgnoreCase)) return;
        _settings.HwMonitorAnchor = anchor;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }

    void SetHwDragUnlockBtn_Click(object sender, RoutedEventArgs e) =>
        SetHwMonitorDragUnlock(!_hwMonitorDragUnlocked);

    void SetHwOffsetXBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || SetHwOffsetXBox == null) return;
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
        if (!_hwMonitorUiReady || _hwUiSyncing || SetHwOffsetYBox == null) return;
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
        bool prevSyncing = _hwUiSyncing;
        _hwUiSyncing = true;
        try
        {
            SetHwOffsetXBox.Text = _settings.HwMonitorOffsetX.ToString(CultureInfo.InvariantCulture);
            SetHwOffsetYBox.Text = _settings.HwMonitorOffsetY.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _hwUiSyncing = prevSyncing;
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
        if (!_hwMonitorUiReady || _hwUiSyncing || SetHwOpacitySlider == null || SetHwOpacityValueTb == null) return;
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

    void SetHwFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || SetHwFontSizeSlider == null || SetHwFontSizeValueText == null) return;
        double fontSize = Math.Clamp(Math.Round(e.NewValue), 9.0, 22.0);
        SetHwFontSizeValueText.Text = $"{(int)fontSize} pt";
        if (Math.Abs(_settings.HwMonitorFontSize - fontSize) < 0.0001) return;
        _settings.HwMonitorFontSize = fontSize;
        if (_hwMonitorWindow != null)
            ApplyHwMonitorFontSizeToWindow(fontSize);
        else if (_settings.HwMonitorEnabled)
            SyncHwMonitorFromSettings();
        ScheduleHwSettingsSave();
    }

    void SetHwFontSizeSlider_DragCompleted(object sender, DragCompletedEventArgs e) =>
        FlushPendingHwSettingsSave();

    void SetTrends_Click(object sender, RoutedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing) return;
        _settings.HwMonitorShowTrends = SetHwTrends.IsChecked == true;
        ApplyTrendPreference();
        SaveHwSettingsNow();
    }

    void ReadTrends_Click(object sender,RoutedEventArgs e)
    {
        var snapshot=_settings.LowPowerMode ? null : _hwMonitorWindow?.TrendSnapshot();
        TrendStats.Text=string.IsNullOrEmpty(snapshot)?Loc.Get("Trends.None"):
            DateTime.Now.ToString("HH:mm:ss")+"   ·   "+Loc.Get("Trends.Stats")+Environment.NewLine+snapshot;
        TrendStats.Visibility=Visibility.Visible;
    }

    void ApplyTrendPreference()
    {
        bool visible = _settings.HwMonitorShowTrends && !_settings.LowPowerMode;
        SetHwTrends.IsChecked = visible;
        SetHwTrends.IsEnabled = !_settings.LowPowerMode;
        TrendInfo.Visibility=visible ? Visibility.Visible : Visibility.Collapsed;
        TrendStats.Visibility=Visibility.Collapsed;
        TrendStats.Text="";
        _hwMonitorWindow?.SetTrends(visible);
    }

    void SetHwShowMetric_Changed(object sender, RoutedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || sender is not CheckBox cb) return;
        if (SetHwShowCpu == null || SetHwShowGpu == null || SetHwShowRam == null ||
            SetHwShowVram == null || SetHwShowNet == null || SetHwShowDisk == null)
            return;

        bool cpu = SetHwShowCpu.IsChecked == true;
        bool gpu = SetHwShowGpu.IsChecked == true;
        bool ram = SetHwShowRam.IsChecked == true;
        bool vram = SetHwShowVram.IsChecked == true;
        bool net = SetHwShowNet.IsChecked == true;
        bool disk = SetHwShowDisk.IsChecked == true;

        // 至少保留 1 项可见指标，避免悬浮窗变空
        if (!cpu && !gpu && !ram && !vram && !net && !disk)
        {
            bool prevSyncing = _hwUiSyncing;
            _hwUiSyncing = true;
            try
            {
                cb.IsChecked = true;
            }
            finally
            {
                _hwUiSyncing = prevSyncing;
            }
            return;
        }

        if (_settings.HwMonitorShowCpu == cpu &&
            _settings.HwMonitorShowGpu == gpu &&
            _settings.HwMonitorShowRam == ram &&
            _settings.HwMonitorShowVram == vram &&
            _settings.HwMonitorShowNet == net &&
            _settings.HwMonitorShowDisk == disk)
            return;

        _settings.HwMonitorShowCpu = cpu;
        _settings.HwMonitorShowGpu = gpu;
        _settings.HwMonitorShowRam = ram;
        _settings.HwMonitorShowVram = vram;
        _settings.HwMonitorShowNet = net;
        _settings.HwMonitorShowDisk = disk;
        SaveHwSettingsNow();
        if (_hwMonitorWindow != null && _hwMonitorService != null)
            ApplyHwMonitorVisibilityToWindow();
        else
            SyncHwMonitorFromSettings();
    }

    void SetHwLayout_Checked(object sender, RoutedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing) return;
        var layout = SetHwLayoutVert?.IsChecked == true ? "vertical" : "horizontal";
        if (string.Equals(_settings.HwMonitorLayout, layout, StringComparison.OrdinalIgnoreCase)) return;
        _settings.HwMonitorLayout = layout;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }

    void SetHwInterval_Checked(object sender, RoutedEventArgs e)
    {
        if (!_hwMonitorUiReady || _hwUiSyncing || sender is not RadioButton rb) return;
        if (rb.Tag is not string raw || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return;
        int clamped = Math.Clamp(parsed, 500, 10000);
        if (_settings.HwMonitorIntervalMs == clamped) return;
        _settings.HwMonitorIntervalMs = clamped;
        SaveHwSettingsNow();
        SyncHwMonitorFromSettings();
    }
}
