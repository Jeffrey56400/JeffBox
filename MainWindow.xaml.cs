using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;

namespace TodoApp;

public partial class MainWindow : Window
{
    enum ToolTab { Todo, Md, Launch }

    ToolTab _tab = ToolTab.Todo;
    Views.MdToolView? _mdView;
    Views.LaunchToolView? _launchView;
    bool _suppressNavChecked;
    bool _shownOnce;
    bool _suppressSaveOnClose;
    bool _handlingWindowDrop;
    bool _startupPromptsRan;
    bool _isAlwaysOnTop;
    Rect? _lastNormalBoundsPx;
    readonly bool _launchedWithExternalFiles;
    readonly ShutdownCoordinator _shutdown = new();
    readonly CancellationTokenSource _lifecycleCts = new();

    static string AppVersion => App.ProductVersion;

    bool _mdCloseConfirmed;

    public ICommand SwitchTodoCommand { get; }
    public ICommand SwitchMdCommand { get; }
    public ICommand SwitchLaunchCommand { get; }

    public bool IsAlwaysOnTop => _isAlwaysOnTop;

    public MainWindow()
    {
        _settings = AppSettings.Current;
        Application.Current.Resources["DisableDecoration"] = _settings.LowPowerMode || SystemParameters.HighContrast;
        Loc.Init(_settings.Language);
        Theme.ApplyAppearance(_settings.Appearance, _settings.LowPowerMode, _settings.Theme, _settings.AccentColor);

        SwitchTodoCommand = new RelayCommand(() => SwitchTool(ToolTab.Todo));
        SwitchMdCommand = new RelayCommand(() => SwitchTool(ToolTab.Md));
        SwitchLaunchCommand = new RelayCommand(() => SwitchTool(ToolTab.Launch));

        InitializeComponent();
        ApplyTaskDensity();
        Loaded += (_, _) => ApplyRowLayout(_previewDensity ?? _settings.Appearance);
        ApplyWindowBackdrop();
        UpdateSettingsResponsiveLayout();
        UpdateDetailDrawerLayout();
        _hwMonitorUiReady = true;
        Views.ThemeDialog.EnsureOwnerVisible = ShowFromTray;
        if (System.Windows.Application.Current is { } app)
            app.SessionEnding += App_SessionEnding;

        InitTodo();
        InitFocus();

        if (App.PendingOpenFiles.Count > 0)
        {
            _launchedWithExternalFiles = true;
            _shownOnce = true;
            var files = App.PendingOpenFiles.ToArray();
            App.PendingOpenFiles.Clear();
            SwitchTool(ToolTab.Md);
            OpenExternalFiles(files);
        }
        else if (App.StartMinimized)
        {
            _tab = _settings.LastTool == "md" ? ToolTab.Md
                 : _settings.LastTool == "launch" ? ToolTab.Launch
                 : ToolTab.Todo;
            var nav = _tab == ToolTab.Md ? NavMd : _tab == ToolTab.Launch ? NavLaunch : NavTodo;
            _suppressNavChecked = true;
            nav.IsChecked = true;
            _suppressNavChecked = false;
            TodoView.Visibility = _tab == ToolTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            _shownOnce = true;
            if (_settings.LastTool == "md") SwitchTool(ToolTab.Md);
            else if (_settings.LastTool == "launch") SwitchTool(ToolTab.Launch);
        }

        InitTodoInputsAndTimers();
        InitDetail();
        InitReminders();

        TodoStorage.SaveFailed += OnStorageSaveFailed;
        AppSettings.SaveFailed += OnStorageSaveFailed;
        LauncherStorage.SaveFailed += OnStorageSaveFailed;

        SetAlwaysOnTop(_settings.AlwaysOnTop, save: false);
        ApplyLanguage();
    }

    Views.MdToolView EnsureMdView()
    {
        if (_mdView == null)
        {
            _mdView = new Views.MdToolView { Visibility = Visibility.Collapsed };
            ToolHost.Children.Add(_mdView);
        }
        return _mdView;
    }

    Views.LaunchToolView EnsureLaunchView()
    {
        if (_launchView == null)
        {
            _launchView = new Views.LaunchToolView { Visibility = Visibility.Collapsed };
            _launchView.Launched += OnLaunchViewLaunched;
            ToolHost.Children.Add(_launchView);
        }
        return _launchView;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        LoadTodosOnInit();

        _hwnd = new WindowInteropHelper(this).Handle;
        _hookSource = HwndSource.FromHwnd(_hwnd);
        _hookSource?.AddHook(WndProc);
        ApplyWindowBackdrop();
        InitDetailOnInit();
        RestoreWindowBounds();
        ApplyWindowBackdrop();
        UpdateSettingsResponsiveLayout();
        UpdateDetailDrawerLayout();
        // 打开位置：鼠标屏居中 / 鼠标附近（设置项）。remember 已由 RestoreWindowBounds 校验；静默启动等首次呼出再定位
        if (!App.StartMinimized && _settings.OpenPosition is "screen" or "near")
            ApplyOpenPosition();
        LocationChanged += (_, _) => CaptureNormalPhysicalBounds();
        SizeChanged += (_, _) =>
        {
            FixMaximizedMargin();
            ApplyRowLayout(_previewDensity ?? _settings.Appearance);
            UpdateSettingsResponsiveLayout();
            UpdateDetailDrawerLayout();
            CaptureNormalPhysicalBounds();
        };
        CaptureNormalPhysicalBounds();

        SystemIntegration.HealOnStartup(_settings.AutoStart, _settings.MdAssociate,
            registerOpenWith: _settings.RegisterOpenWith);
        InitTray();
        if (AppSettings.LastLoadFailed)
        {
            _trayTipShown = true;
            ShowTrayWarning(Loc.Get("Shell.SettingsCorruptTitle"), Loc.Get("Shell.SettingsCorruptMsg"));
        }
        if (TodoStorage.LastLoadFailed)
        {
            _trayTipShown = true;
            ShowTrayWarning(Loc.Get("DataCorruptTitle"), Loc.Get(TodoStorage.MissingIndex ? "Recovery.Missing" : "DataCorruptHint"));
        }
        InitHotkeyBoxes();
        ApplyAllHotkeys();
        InitHwMonitor();
        UpdateCloseTooltip();
        UpdatePinButtonState();

        if (App.StartMinimized)
            _trayTipShown = true; // 静默启动不弹提示
        else
            _ = Dispatcher.BeginInvoke(() => _ = RunStartupPromptsIfReadyAsync(), DispatcherPriority.Loaded);

        ScheduleStartupAutoBackup();
        ConfigureUpdateChecks();
    }

    DailyBackupScheduler? _dailyBackup;

    void ScheduleStartupAutoBackup()
    {
        if (!App.SkipStartupForTests)
            _dailyBackup ??= new DailyBackupScheduler();
    }

    internal async Task<bool> RunScheduledAutoBackupAsync(TimeSpan delay, string expectedDataDir, CancellationToken ct)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || _shutdown.IsClosingCommitted)
                return false;
            if (!string.Equals(AppPaths.DataDir, expectedDataDir, StringComparison.OrdinalIgnoreCase))
                return false;
            return await Task.Run(() => DataBackup.TryCreateDailyAutoBackup(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MainWindow.AutoBackup", "Scheduled daily auto-backup failed", ex);
            return false;
        }
    }

    internal async Task RunStartupPromptsIfReadyAsync()
    {
        if (_startupPromptsRan || !IsVisible || WindowState == WindowState.Minimized) return;
        if (_shutdown.IsConfirming || _shutdown.IsClosingCommitted) return;
        _startupPromptsRan = true;

        try
        {
            if (!_settings.FirstRunGuideShown && !AppSettings.LastLoadFailed)
                ShowFirstRunGuide();

            if (DataBackup.FindInterruptedImport() is { } interruptedImport &&
                await Views.ThemeDialog.ConfirmAsync(DataBackup.BuildInterruptedImportPrompt(interruptedImport),
                    okText: Loc.Get("Backup.ImportInterruptedAction")))
                DataBackup.ResolveInterruptedImport(interruptedImport);

            if (AppSettings.LastLoadFailed)
                await HandleSettingsCorruptionPromptAsync();

            if (TodoStorage.LastLoadFailed)
                await Views.ThemeDialog.AlertAsync(Loc.Get("DataCorruptTitle"), Loc.Get(TodoStorage.MissingIndex ? "Recovery.Missing" : "DataCorruptHint"));

            if (!_launchedWithExternalFiles && _mdView == null && _tab != ToolTab.Md && MdDraftStore.HasPendingDraft())
            {
                if (await Views.ThemeDialog.ConfirmAsync(
                        Loc.Get("Shell.PendingDraftMsg"),
                        okText: Loc.Get("Shell.PendingDraftAction")))
                {
                    ShowFromTray();
                    SwitchTool(ToolTab.Md);
                    await EnsureMdView().RecoverPendingDraftAsync(promptConfirm: false);
                }
                else
                {
                    Views.MdToolView.NoteStartupDraftPromptDeclined();
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.StartupPrompts", ex);
        }
    }

    internal async Task HandleSettingsCorruptionPromptAsync()
    {
        if (!AppSettings.LastLoadFailed) return;
        var backup = AppSettings.LastLoadBackupPath;
        var msg = !string.IsNullOrWhiteSpace(backup)
            ? Loc.F("Shell.SettingsCorruptBackupFmt", backup)
            : Loc.Get("Shell.SettingsCorruptMsg");
        var reset = await Views.ThemeDialog.ConfirmAsync(msg, okText: Loc.Get("Shell.SettingsCorruptReset"));
        if (!reset) return;

        _settings = AppSettings.ResetAfterCorruption();
        SetHwMonitorDragUnlock(false);
        Loc.SetLang(_settings.Language);
        Theme.ApplyAppearance(_settings.Appearance, _settings.LowPowerMode, _settings.Theme, _settings.AccentColor);
        ApplyWindowBackdrop();
        SetAlwaysOnTop(_settings.AlwaysOnTop, save: false);
        ApplyLanguage();
        _launchView?.SetViewMode(_settings.LauncherViewMode, save: false);
        SyncAccentChecks();
        SyncAccentSwatchColors();
        ApplyAllHotkeys();
        SyncCloseBehavior();
        SyncLaunchHide();
        SyncMdAssoc();
        RefreshHwMonitorScreenList();
        SyncHwMonitorSettingsUi();
        SyncHwMonitorTrayCheck();
        SyncHwMonitorFromSettings();
        if (!_settings.FirstRunGuideShown)
            ShowFirstRunGuide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if (!_suppressSaveOnClose && (_forceExit || !_settings.MinimizeToTray) && !ToolboxReadyToExit())
        {
            e.Cancel = true;
            _forceExit = _mdCloseConfirmed = false;
            _shutdown.ResetAfterBackupFailure();
            return;
        }
        _shutdown.ForceExit = _forceExit;
        _shutdown.MdCloseConfirmed = _mdCloseConfirmed;

        bool hasDirtyMd = _mdView is { IsDirty: true };
        bool isVisibleAndNotMin = IsVisible && WindowState != WindowState.Minimized;
        var action = _shutdown.BeginClosing(
            _settings.MinimizeToTray,
            hasDirtyMd,
            isVisibleAndNotMin,
            out bool showBeforePrompt);

        switch (action)
        {
            case CloseAction.CancelInProgress:
                e.Cancel = true;
                return;

            case CloseAction.HideToTray:
                e.Cancel = true;
                SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);
                if (!_suppressSaveOnClose)
                    SaveWindowBounds();
                HideToTray(showTip: true);
                return;

            case CloseAction.PromptConfirm:
                e.Cancel = true;
                _ = Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        if (showBeforePrompt)
                            ShowFromTray();
                        var confirmed = await _mdView!.ConfirmDiscardAsync();
                        _shutdown.CompleteConfirmation(confirmed);
                        _forceExit = _shutdown.ForceExit;
                        _mdCloseConfirmed = _shutdown.MdCloseConfirmed;
                        if (confirmed)
                            Close();
                    }
                    catch (Exception ex)
                    {
                        _shutdown.CompleteConfirmation(false);
                        _forceExit = _shutdown.ForceExit;
                        _mdCloseConfirmed = _shutdown.MdCloseConfirmed;
                        AppLog.Error("MainWindow.ConfirmExit", ex);
                    }
                });
                return;

            case CloseAction.AllowClose:
                if (!_suppressSaveOnClose)
                {
                    SaveWindowBounds();
                    if (!TrySaveSession(allowProtected: true))
                    {
                        e.Cancel = true;
                        _forceExit = _mdCloseConfirmed = false;
                        _shutdown.ResetAfterBackupFailure();
                        PresentStorageSaveFailure();
                        // A hidden owner cannot be shown until WPF returns from the cancelled Close.
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (_shutdown.IsClosingCommitted || _lifecycleCts.IsCancellationRequested) return;
                            _ = Views.ThemeDialog.AlertAsync(Loc.Get("Shell.SaveFailedTitle"), Loc.Get("Shell.SaveFailedMsg"));
                        });
                    }
                }
                return;
        }
    }

    void App_SessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (!_suppressSaveOnClose && !ToolboxReadyToExit())
        {
            e.Cancel = true;
            return;
        }
        _shutdown.ForceExit = _forceExit;
        _shutdown.MdCloseConfirmed = _mdCloseConfirmed;
        bool hasDirtyMd = _mdView is { IsDirty: true };
        if (!_suppressSaveOnClose)
        {
            SaveWindowBounds();
            if (!TrySaveSession(allowProtected: true))
            {
                e.Cancel = true;
                ShowFromTray();
                PresentStorageSaveFailure();
                return;
            }
            FlushTodoOnClose();
        }
        var action = _shutdown.BeginSessionEnding(hasDirtyMd);
        _forceExit = _shutdown.ForceExit;
        _mdCloseConfirmed = _shutdown.MdCloseConfirmed;

        switch (action)
        {
            case SessionEndingAction.CancelInProgress:
                e.Cancel = true;
                ShowFromTray();
                break;
            case SessionEndingAction.CancelAndPrompt:
                e.Cancel = true;
                _ = Dispatcher.BeginInvoke(() => Close());
                break;
            case SessionEndingAction.AllowSessionEnd:
                ShutdownHwMonitor();
                break;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            if (System.Windows.Application.Current is { } app)
                app.SessionEnding -= App_SessionEnding;
            if (ReferenceEquals(Views.ThemeDialog.EnsureOwnerVisible?.Target, this))
                Views.ThemeDialog.EnsureOwnerVisible = null;
            TodoStorage.SaveFailed -= OnStorageSaveFailed;
            AppSettings.SaveFailed -= OnStorageSaveFailed;
            LauncherStorage.SaveFailed -= OnStorageSaveFailed;
            Services.Theme.Changed -= OnTodoThemeChanged;

            _updateTimer?.Stop();
            ClearSearchCache();
            if (_activePalette is { IsVisible: true } palette) palette.Close();
            CloseToolboxServices();
            _capture?.EndSession();
            DismissFocusBar();
            _focusTick?.Stop();
            EndFocusEntry(DateTimeOffset.UtcNow);
            _dailyBackup?.Dispose();
            try { _lifecycleCts.Cancel(); }
            catch (ObjectDisposedException) { }
            _lifecycleCts.Dispose();

            if (!_suppressSaveOnClose)
            {
                FlushTodoOnClose();
                LauncherStorage.Flush();
                SaveHwSettingsNow();
            }
        }
        finally
        {
            try { StopTodoTimers(); } catch (Exception ex) { AppLog.Warn("MainWindow.OnClosed", "StopTodoTimers failed", ex); }
            try { ShutdownHwMonitor(); } catch (Exception ex) { AppLog.Warn("MainWindow.OnClosed", "ShutdownHwMonitor failed", ex); }
            try { DisposeTray(); } catch (Exception ex) { AppLog.Warn("MainWindow.OnClosed", "DisposeTray failed", ex); }
            try { UnregisterAllHotkeys(); } catch (Exception ex) { AppLog.Warn("MainWindow.OnClosed", "UnregisterAllHotkeys failed", ex); }
            base.OnClosed(e);
        }
    }

    Grid? GetActiveThemeDialogOverlay()
    {
        if (!Views.ThemeDialog.IsOpen || RootGrid == null) return null;
        for (int i = RootGrid.Children.Count - 1; i >= 0; i--)
        {
            if (RootGrid.Children[i] is not Grid g) continue;
            if (ReferenceEquals(g, TitleBarGrid) ||
                ReferenceEquals(g, ToolHost) ||
                ReferenceEquals(g, DetailOverlay) ||
                ReferenceEquals(g, MoveOverlay) ||
                ReferenceEquals(g, SettingsOverlay) ||
                ReferenceEquals(g, BannerHost) ||
                i == 0)
                continue;
            return g;
        }
        return null;
    }

    internal void FocusActiveThemeDialog()
    {
        var overlay = GetActiveThemeDialogOverlay();
        if (overlay == null) return;
        if (IsDescendantOrOwnedPopup(Keyboard.FocusedElement as DependencyObject, overlay))
            return;
        overlay.UpdateLayout();
        overlay.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Views.ThemeDialog.TryHandleEscape())
        {
            e.Handled = true;
            return;
        }
        if (Views.ThemeDialog.IsOpen)
        {
            var tdOverlay = GetActiveThemeDialogOverlay();
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (tdOverlay != null && !IsDescendantOrOwnedPopup(focused, tdOverlay))
            {
                if (e.Key == Key.Tab)
                    FocusActiveThemeDialog();
                e.Handled = true;
                return;
            }
            if (IsWindowOrBehindShortcut(e.Key, e.KeyboardDevice.Modifiers))
                e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && IsEventFromOpenDropdownOrPopup(e.OriginalSource as DependencyObject))
            return;

        if (e.Key == Key.Escape && _hwMonitorDragUnlocked)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            var src = e.OriginalSource as DependencyObject ?? focused;
            if (!IsInsideHotkeyBoxCapture(src) && !IsInsideHotkeyBoxCapture(focused))
            {
                SetHwMonitorDragUnlock(false);
                e.Handled = true;
                return;
            }
        }

        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            HandleSettingsOverlayPreviewKeyDown(e);
            return;
        }

        if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && e.Key == Key.K)
        {
            e.Handled = true;
            if (!e.IsRepeat) OpenPalette();
            return;
        }

        if (TryHandleDetailKey(e)) return;

        if (MoveOverlay.Visibility == Visibility.Visible)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (!IsDescendantOrOwnedPopup(focused, MoveOverlay))
            {
                if (e.Key == Key.Tab)
                    MoveSearchBox.Focus();
                e.Handled = true;
                return;
            }
            if (IsWindowOrBehindShortcut(e.Key, e.KeyboardDevice.Modifiers))
                e.Handled = true;
            return;
        }

        if (DetailOverlay.Visibility == Visibility.Visible)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            bool inDetail = IsDescendantOrOwnedPopup(focused, DetailOverlay) ||
                            (UndoToast.Visibility == Visibility.Visible && IsDescendantOrOwnedPopup(focused, UndoToast));
            if (!IsDetailSplitMode)
            {
                if (!inDetail)
                {
                    if (e.Key == Key.Tab)
                        DetailTitleBox.Focus();
                    e.Handled = true;
                    return;
                }
                if (IsWindowOrBehindShortcut(e.Key, e.KeyboardDevice.Modifiers))
                    e.Handled = true;
                return;
            }
            if (inDetail)
            {
                if (!(e.KeyboardDevice.Modifiers == ModifierKeys.Control && e.Key is Key.F or Key.N))
                {
                    if (IsWindowOrBehindShortcut(e.Key, e.KeyboardDevice.Modifiers))
                        e.Handled = true;
                    return;
                }
            }
        }

        if (e.KeyboardDevice.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T)
        {
            ToggleAlwaysOnTop();
            e.Handled = true;
            return;
        }

        if (TryHandleToolSwitchShortcut(e.Key, e.KeyboardDevice.Modifiers))
        {
            e.Handled = true;
            return;
        }

        TryHandleTodoKey(e);
    }

    internal bool TryHandleToolSwitchShortcut(Key key, ModifierKeys mods)
    {
        if (SettingsOverlay.Visibility == Visibility.Visible ||
            DetailOverlay.Visibility == Visibility.Visible ||
            MoveOverlay.Visibility == Visibility.Visible ||
            Views.ThemeDialog.IsOpen)
            return false;

        if (mods == ModifierKeys.Control)
        {
            if (key is Key.D1 or Key.NumPad1) { SwitchTool(ToolTab.Todo); return true; }
            if (key is Key.D2 or Key.NumPad2) { SwitchTool(ToolTab.Md); return true; }
            if (key is Key.D3 or Key.NumPad3) { SwitchTool(ToolTab.Launch); return true; }
            if (key == Key.Tab)
            {
                SwitchTool((ToolTab)(((int)_tab + 1) % 3));
                return true;
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Tab)
        {
            SwitchTool((ToolTab)(((int)_tab + 2) % 3));
            return true;
        }
        return false;
    }

    void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (Views.ThemeDialog.IsOpen)
        {
            var tdOverlay = GetActiveThemeDialogOverlay();
            if (tdOverlay == null || !IsDescendantOrOwnedPopup(focused, tdOverlay))
            {
                e.Handled = true;
                FocusActiveThemeDialog();
            }
            return;
        }
        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            if (!IsDescendantOrOwnedPopup(focused, SettingsOverlay))
                e.Handled = true;
            return;
        }
        if (MoveOverlay.Visibility == Visibility.Visible)
        {
            if (!IsDescendantOrOwnedPopup(focused, MoveOverlay))
                e.Handled = true;
            return;
        }
        if (DetailOverlay.Visibility == Visibility.Visible && !IsDetailSplitMode)
        {
            if (!IsDescendantOrOwnedPopup(focused, DetailOverlay))
                e.Handled = true;
        }
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled) return;
        if (DueDatePicker?.FindName("CalPopup") is Popup p1 && p1.IsOpen)
        {
            p1.IsOpen = false;
            DueDatePicker.FocusField();
            e.Handled = true;
            return;
        }
        if (NewDatePicker?.FindName("CalPopup") is Popup p2 && p2.IsOpen)
        {
            p2.IsOpen = false;
            NewDatePicker.FocusField();
            e.Handled = true;
        }
    }

    void HandleSettingsOverlayPreviewKeyDown(KeyEventArgs e)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        var src = e.OriginalSource as DependencyObject ?? focused;

        if (IsInsideHotkeyBoxCapture(src) || IsInsideHotkeyBoxCapture(focused))
            return;

        if (e.Key == Key.Escape)
        {
            CloseSettings();
            e.Handled = true;
            return;
        }

        bool focusInSettings = IsDescendantOrOwnedPopup(focused, SettingsOverlay);
        if (!focusInSettings)
        {
            if (e.Key == Key.Tab)
                FocusSettingsOnOpen();
            e.Handled = true;
            return;
        }

        if (IsWindowOrBehindShortcut(e.Key, e.KeyboardDevice.Modifiers))
            e.Handled = true;
    }

    internal static bool IsWindowOrBehindShortcut(Key key, ModifierKeys mods)
    {
        if ((mods & ModifierKeys.Control) != 0)
        {
            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.T)
                return true;
            return key is Key.S or Key.N or Key.F
                or Key.D1 or Key.D2 or Key.D3
                or Key.NumPad1 or Key.NumPad2 or Key.NumPad3
                or Key.Tab;
        }
        return false;
    }

    static bool IsInsideHotkeyBoxCapture(DependencyObject? cur)
    {
        while (cur != null)
        {
            if (cur is Views.HotkeyBox hb)
                return hb.FindName("Box") is FrameworkElement box && box.IsKeyboardFocused;
            DependencyObject? next = null;
            if (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                next = VisualTreeHelper.GetParent(cur);
            cur = next ?? LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    bool IsEventFromOpenDropdownOrPopup(DependencyObject? source)
    {
        if (IsWithinOpenPopupOrCombo(source ?? Keyboard.FocusedElement as DependencyObject))
            return true;
        return IsAnyDateFieldPopupOpen();
    }

    bool IsWithinOpenPopupOrCombo(DependencyObject? cur)
    {
        while (cur != null)
        {
            if (cur is System.Windows.Controls.ComboBox cb && cb.IsDropDownOpen)
                return true;
            if (cur is Popup p && p.IsOpen && !ReferenceEquals(p, PreviewPopup))
                return true;
            if (cur is FrameworkElement fe && fe.Parent is Popup parentPopup &&
                parentPopup.IsOpen && !ReferenceEquals(parentPopup, PreviewPopup))
                return true;
            if (cur is Views.DateField df && df.FindName("CalPopup") is Popup cal && cal.IsOpen)
                return true;

            DependencyObject? next = null;
            if (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                next = VisualTreeHelper.GetParent(cur);
            cur = next ?? LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    bool IsAnyDateFieldPopupOpen() =>
        (DueDatePicker?.FindName("CalPopup") is Popup p1 && p1.IsOpen)
        || (NewDatePicker?.FindName("CalPopup") is Popup p2 && p2.IsOpen);

    static bool IsDescendantOrOwnedPopup(DependencyObject? cur, DependencyObject root)
    {
        while (cur != null)
        {
            if (ReferenceEquals(cur, root)) return true;
            if (cur is Popup p && p.PlacementTarget is DependencyObject target)
            {
                cur = target;
                continue;
            }
            DependencyObject? next = null;
            if (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                next = VisualTreeHelper.GetParent(cur);
            cur = next ?? LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    // ---------- 窗口按钮（含标题栏置顶 Pin） ----------

    public void SetAlwaysOnTop(bool on) => SetAlwaysOnTop(on, save: true);

    void SetAlwaysOnTop(bool on, bool save)
    {
        _isAlwaysOnTop = on;
        if (Topmost != on)
            Topmost = on;
        UpdatePinButtonState();
        if (save && _settings.AlwaysOnTop != on)
        {
            _settings.AlwaysOnTop = on;
            if (!_suppressSaveOnClose)
                _settings.Save();
        }
    }

    public void ToggleAlwaysOnTop() => SetAlwaysOnTop(!_isAlwaysOnTop);

    void PinBtn_Click(object sender, RoutedEventArgs e) => SetAlwaysOnTop(PinBtn.IsChecked == true);

    internal void UpdatePinButtonState()
    {
        if (PinBtn == null) return;
        if (PinBtn.IsChecked != _isAlwaysOnTop)
            PinBtn.IsChecked = _isAlwaysOnTop;
        if (PinBtnIcon != null)
            PinBtnIcon.Text = _isAlwaysOnTop ? "\uE840" : "\uE718";
        var tip = Loc.Get(_isAlwaysOnTop ? "Todo.UnpinWindowTip" : "Todo.PinWindowTip");
        PinBtn.ToolTip = tip;
        AutomationProperties.SetName(PinBtn, tip);
    }

    void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void MaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if ((e.Property == VisibilityProperty && e.NewValue is Visibility vis && vis != Visibility.Visible) ||
            (e.Property == IsVisibleProperty && e.NewValue is false))
        {
            if (_hwMonitorDragUnlocked)
                SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);
        }
    }

    internal BackdropTier CurrentBackdropTier { get; private set; }

    internal double GetEffectiveWindowWidth()
    {
        if (ActualWidth > 0) return ActualWidth;
        if (double.IsFinite(Width) && Width > 0) return Width;
        return 680.0;
    }

    internal BackdropTier ApplyWindowBackdrop()
    {
        if (ThemeFlipIcon != null) ThemeFlipIcon.Text = Theme.IsDark ? "\uE706" : "\uE708";
        var tier = Win11Backdrop.Apply(this, _hwnd, Theme.IsDark, _settings.LowPowerMode);
        CurrentBackdropTier = tier;

        if (tier == BackdropTier.Win11Mica)
            Background = Brushes.Transparent;
        else
            SetResourceReference(BackgroundProperty, "ShellBg");

        bool maximized = WindowState == WindowState.Maximized;
        if (WindowFrameBorder != null)
        {
            WindowFrameBorder.BorderThickness = tier == BackdropTier.Win10Solid && !maximized
                ? new Thickness(1)
                : new Thickness(0);
        }

        var workspaceCorner = maximized ? new CornerRadius(0) : new CornerRadius(Theme.Radius(12), 0, 0, 0);
        if (WorkspaceBorder != null)
            WorkspaceBorder.CornerRadius = workspaceCorner;
        if (SettingsCard != null)
            SettingsCard.CornerRadius = workspaceCorner;
        if (OverlayMask != null)
            OverlayMask.CornerRadius = workspaceCorner;

        return tier;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized && _hwMonitorDragUnlocked)
            SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);
        if (MaxBtnIcon != null)
            MaxBtnIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        FixMaximizedMargin();
        ApplyWindowBackdrop();
        UpdateSettingsResponsiveLayout();
        UpdateDetailDrawerLayout();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        FixMaximizedMargin(newDpi);
        _tray?.ReloadIcon((uint)Math.Max(96, Math.Round(newDpi.PixelsPerInchX)));
    }

    void FixMaximizedMargin(DpiScale? dpiOverride = null)
    {
        if (RootGrid == null) return;
        if (WindowState != WindowState.Maximized)
        {
            RootGrid.Margin = new Thickness(0);
            return;
        }
        RootGrid.Margin = Win11Backdrop.MaximizedMargin(dpiOverride ?? VisualTreeHelper.GetDpi(this));
    }

    // ---------- 工具切换 ----------

    void NavTodo_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressNavChecked) SwitchTool(ToolTab.Todo);
    }

    void NavMd_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressNavChecked) SwitchTool(ToolTab.Md);
    }

    void NavLaunch_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressNavChecked) SwitchTool(ToolTab.Launch);
    }

    void NavRailTool_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsOverlay?.Visibility != Visibility.Visible)
            return;
        CloseSettings();
        if (ReferenceEquals(sender, NavMd))
            SwitchTool(ToolTab.Md);
        else if (ReferenceEquals(sender, NavLaunch))
            SwitchTool(ToolTab.Launch);
        else
            SwitchTool(ToolTab.Todo);
    }

    void SwitchTool(ToolTab tab)
    {
        if (ToolHost == null) return;
        if (tab != _tab && _activeProject!=null)
        {
            SaveProjectPlace();
            _activeProject=null;
        }
        if (tab != ToolTab.Todo)
        {
            if (MoveOverlay?.Visibility == Visibility.Visible)
                CloseMoveOverlay();
            if (DetailOverlay?.Visibility == Visibility.Visible)
                CloseDetail();
        }
        var changing = tab != _tab;
        _tab = tab;
        var nav = tab == ToolTab.Md ? NavMd : tab == ToolTab.Launch ? NavLaunch : NavTodo;
        if (nav.IsChecked != true)
        {
            _suppressNavChecked = true;
            nav.IsChecked = true;
            _suppressNavChecked = false;
        }
        if (changing)
        {
            _settings.LastTool = tab == ToolTab.Md ? "md" : tab == ToolTab.Launch ? "launch" : "todo";
            _settings.Save();
        }
        if (tab != ToolTab.Md)
            Title = Loc.Get("AppTitle");

        TodoView.Visibility = tab == ToolTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        if (_mdView != null) _mdView.Visibility = tab == ToolTab.Md ? Visibility.Visible : Visibility.Collapsed;
        if (_launchView != null) _launchView.Visibility = tab == ToolTab.Launch ? Visibility.Visible : Visibility.Collapsed;
        UpdateDetailDrawerLayout();

        if (tab == ToolTab.Md)
        {
            var mv = EnsureMdView();
            mv.Visibility = Visibility.Visible;
            mv.OnShown();
            mv.FocusEditor();
        }
        else if (tab == ToolTab.Launch)
        {
            var lv = EnsureLaunchView();
            lv.Visibility = Visibility.Visible;
            lv.OnShown();
        }
        else if (changing && IsLoaded)
        {
            InputBox.Focus();
        }
    }

    // ---------- 窗口级拖拽：md 文件直接丢进窗口 = 笔记工具打开 ----------

    void Window_DragOver(object sender, DragEventArgs e) => e.Handled = true;

    async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_handlingWindowDrop) return;
        _handlingWindowDrop = true;
        try
        {
            if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            var md = Array.Find(files, f =>
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                return (ext is ".md" or ".markdown" or ".txt") && File.Exists(f);
            });
            if (md == null) return;
            e.Handled = true;
            CloseOverlaysBeforeToolSwitch();
            SwitchTool(ToolTab.Md);
            await EnsureMdView().OpenExternalAsync(md);
        }
        catch (Exception ex)
        {
            AppLog.Error("Window.Drop", ex);
        }
        finally
        {
            _handlingWindowDrop = false;
        }
    }

    // ---------- 窗口状态持久化与混合 DPI / 多屏热插拔可见性保护 ----------

    bool TryGetPhysicalNormalRect(out Rect pxRect)
    {
        pxRect = default;
        if (_hwnd == IntPtr.Zero || WindowState != WindowState.Normal)
            return false;
        if (!Native.GetWindowRect(_hwnd, out var wr))
            return false;
        int w = wr.right - wr.left;
        int h = wr.bottom - wr.top;
        if (w <= 0 || h <= 0 || wr.left <= -30000 || wr.top <= -30000)
            return false;
        pxRect = new Rect(wr.left, wr.top, w, h);
        return true;
    }

    void CaptureNormalPhysicalBounds()
    {
        if (IsLoaded && TryGetPhysicalNormalRect(out var px))
            _lastNormalBoundsPx = px;
    }

    internal static bool IsPhysicalWindowVisibleOnMonitors(
        Rect physicalWindowBounds,
        IReadOnlyList<(Native.RECT WorkArea, bool IsPrimary, uint Dpi)> monitors)
    {
        if (monitors == null || monitors.Count == 0) return false;
        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            double scale = (m.Dpi > 0 ? m.Dpi : 96.0) / 96.0;
            var waPx = new Rect(
                m.WorkArea.left,
                m.WorkArea.top,
                m.WorkArea.right - m.WorkArea.left,
                m.WorkArea.bottom - m.WorkArea.top);
            if (WindowBounds.IsTitleBarVisibleInAnyWorkArea(
                    physicalWindowBounds,
                    [waPx],
                    titleBarHeight: 44.0 * scale,
                    minVisibleWidth: 80.0 * scale,
                    minVisibleHeight: 24.0 * scale))
                return true;
        }
        return false;
    }

    internal bool IsCurrentWindowVisibleOnAnyMonitor()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var wr))
            return false;
        int w = wr.right - wr.left;
        int h = wr.bottom - wr.top;
        if (w <= 0 || h <= 0) return false;
        var monitors = Native.EnumMonitorInfos();
        if (monitors.Count == 0) return true;
        return IsPhysicalWindowVisibleOnMonitors(new Rect(wr.left, wr.top, w, h), monitors);
    }

    void OnDisplayChanged()
    {
        if (IsVisible && WindowState != WindowState.Minimized && !IsCurrentWindowVisibleOnAnyMonitor())
            ApplyOpenPositionCore("screen");
        FixMaximizedMargin();
        RefreshHwMonitorScreenList();
        RepositionHwMonitor();
    }

    /// <summary>
    /// 按设置把窗口挪到目标位置：
    /// - screen=鼠标所在显示器工作区居中，near=以鼠标为中心；
    /// - remember=保持上次位置，但若外接副屏已拔除导致标题栏不在任一在位显示器工作区内，自动回退到鼠标所在屏居中。
    /// </summary>
    internal void ApplyOpenPosition()
    {
        var mode = _settings.OpenPosition;
        if (mode != "screen" && mode != "near")
        {
            if (_hwnd == IntPtr.Zero || IsCurrentWindowVisibleOnAnyMonitor())
                return;
            mode = "screen";
        }
        ApplyOpenPositionCore(mode);
    }

    void ApplyOpenPositionCore(string mode)
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            if (!Native.GetCursorPos(out var pt)) return;
            var mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO
            {
                cbSize = Marshal.SizeOf<Native.MONITORINFO>(),
            };
            if (!Native.GetMonitorInfo(mon, ref mi)) return;
            var work = mi.rcWork;
            if (work.right <= work.left || work.bottom <= work.top) return;

            bool wasMax = WindowState == WindowState.Maximized;
            if (wasMax) WindowState = WindowState.Normal;

            if (!Native.GetWindowRect(_hwnd, out var wr)) return;
            uint sourceDpi = Native.GetDpiForWindowSafe(_hwnd);
            uint targetDpi = Native.GetMonitorDpiSafe(mon);

            var pos = WindowBounds.ComputeOpenPosition(
                work, pt,
                wr.right - wr.left, wr.bottom - wr.top,
                sourceDpi, targetDpi, mode);

            Native.SetWindowPos(_hwnd, IntPtr.Zero, pos.Left, pos.Top, 0, 0,
                Native.SWP_NOZORDER | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

            // 若跨 DPI 屏引发 WM_DPICHANGED 缩放，按新尺寸再夹回目标工作区
            if (sourceDpi != targetDpi && Native.GetWindowRect(_hwnd, out var newWr))
            {
                var finalPos = WindowBounds.ComputeOpenPosition(
                    work, pt,
                    newWr.right - newWr.left, newWr.bottom - newWr.top,
                    targetDpi, targetDpi, mode);
                if (newWr.left != finalPos.Left || newWr.top != finalPos.Top)
                {
                    Native.SetWindowPos(_hwnd, IntPtr.Zero, finalPos.Left, finalPos.Top, 0, 0,
                        Native.SWP_NOZORDER | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                }
            }

            CaptureNormalPhysicalBounds();
            if (wasMax) WindowState = WindowState.Maximized;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MainWindow.ApplyOpenPosition", "Failed applying open position", ex);
        }
    }

    internal static (bool Restored, PixelRect PhysicalBounds, double LogicalW, double LogicalH) ResolveMixedDpiRestoreBounds(
        double winX,
        double winY,
        double winW,
        double winH,
        double minW,
        double minH,
        double defaultW,
        double defaultH,
        IReadOnlyList<(Native.RECT WorkArea, bool IsPrimary, uint Dpi)> monitors,
        (Native.RECT WorkArea, uint Dpi) fallbackMonitor)
    {
        if (double.IsFinite(winX) && double.IsFinite(winY) &&
            double.IsFinite(winW) && double.IsFinite(winH) &&
            winW >= minW && winH >= minH &&
            monitors != null)
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                var m = monitors[i];
                double scale = (m.Dpi > 0 ? m.Dpi : 96.0) / 96.0;
                var waPx = new Rect(
                    m.WorkArea.left,
                    m.WorkArea.top,
                    m.WorkArea.right - m.WorkArea.left,
                    m.WorkArea.bottom - m.WorkArea.top);
                var candPx = new Rect(winX, winY, winW * scale, winH * scale);
                if (WindowBounds.IsTitleBarVisibleInAnyWorkArea(
                        candPx,
                        [waPx],
                        titleBarHeight: 44.0 * scale,
                        minVisibleWidth: 80.0 * scale,
                        minVisibleHeight: 24.0 * scale))
                {
                    int px = (int)Math.Round(winX);
                    int py = (int)Math.Round(winY);
                    int pw = Math.Max(1, (int)Math.Round(winW * scale));
                    int ph = Math.Max(1, (int)Math.Round(winH * scale));
                    return (true, new PixelRect(px, py, pw, ph), winW, winH);
                }
            }
        }

        double fbScale = (fallbackMonitor.Dpi > 0 ? fallbackMonitor.Dpi : 96.0) / 96.0;
        double fbWaW = (fallbackMonitor.WorkArea.right - fallbackMonitor.WorkArea.left) / fbScale;
        double fbWaH = (fallbackMonitor.WorkArea.bottom - fallbackMonitor.WorkArea.top) / fbScale;

        double w = (double.IsFinite(winW) && winW >= minW) ? winW : defaultW;
        double h = (double.IsFinite(winH) && winH >= minH) ? winH : defaultH;
        if (fbWaW > 0) w = Math.Clamp(w, Math.Min(minW, fbWaW), fbWaW);
        if (fbWaH > 0) h = Math.Clamp(h, Math.Min(minH, fbWaH), fbWaH);

        int fpw = Math.Max(1, (int)Math.Round(w * fbScale));
        int fph = Math.Max(1, (int)Math.Round(h * fbScale));
        int waPxW = fallbackMonitor.WorkArea.right - fallbackMonitor.WorkArea.left;
        int waPxH = fallbackMonitor.WorkArea.bottom - fallbackMonitor.WorkArea.top;
        int fpx = fallbackMonitor.WorkArea.left + Math.Max(0, (waPxW - fpw) / 2);
        int fpy = fallbackMonitor.WorkArea.top + Math.Max(0, (waPxH - fph) / 2);

        return (false, new PixelRect(fpx, fpy, fpw, fph), w, h);
    }

    void RestoreWindowBounds()
    {
        bool hasSaved = !double.IsNaN(_settings.WinX) && !double.IsNaN(_settings.WinY) &&
                        !double.IsNaN(_settings.WinW) && !double.IsNaN(_settings.WinH);
        if (!hasSaved && !_settings.WinMax)
            return;

        var monitors = Native.EnumMonitorInfos();
        (Native.RECT WorkArea, uint Dpi) fallbackMon = default;
        bool hasFallback = false;

        if (Native.GetCursorPos(out var pt))
        {
            var hMon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (hMon != IntPtr.Zero && Native.GetMonitorInfo(hMon, ref mi) &&
                mi.rcWork.right > mi.rcWork.left && mi.rcWork.bottom > mi.rcWork.top)
            {
                fallbackMon = (mi.rcWork, Native.GetMonitorDpiSafe(hMon));
                hasFallback = true;
            }
        }
        if (!hasFallback)
        {
            foreach (var m in monitors)
            {
                if (m.IsPrimary || !hasFallback)
                {
                    fallbackMon = (m.WorkArea, m.Dpi);
                    hasFallback = true;
                    if (m.IsPrimary) break;
                }
            }
        }
        if (!hasFallback)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            uint curDpi = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchX));
            double sx = curDpi / 96.0;
            var wa = SystemParameters.WorkArea;
            fallbackMon = (new Native.RECT
            {
                left = (int)Math.Round(wa.Left * sx),
                top = (int)Math.Round(wa.Top * sx),
                right = (int)Math.Round(wa.Right * sx),
                bottom = (int)Math.Round(wa.Bottom * sx),
            }, curDpi);
        }

        var resolved = ResolveMixedDpiRestoreBounds(
            _settings.WinX, _settings.WinY, _settings.WinW, _settings.WinH,
            MinWidth, MinHeight, Width, Height,
            monitors, fallbackMon);

        WindowStartupLocation = WindowStartupLocation.Manual;
        if (_hwnd != IntPtr.Zero)
        {
            Native.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                resolved.PhysicalBounds.Left,
                resolved.PhysicalBounds.Top,
                resolved.PhysicalBounds.Width,
                resolved.PhysicalBounds.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        else
        {
            Left = resolved.PhysicalBounds.Left;
            Top = resolved.PhysicalBounds.Top;
        }
        Width = resolved.LogicalW;
        Height = resolved.LogicalH;
        _lastNormalBoundsPx = new Rect(
            resolved.PhysicalBounds.Left,
            resolved.PhysicalBounds.Top,
            resolved.PhysicalBounds.Width,
            resolved.PhysicalBounds.Height);

        if (_settings.WinMax)
            WindowState = WindowState.Maximized;
    }

    void SaveWindowBounds()
    {
        try
        {
            if (_activeProject!=null && _settings.RecentLaunchesEnabled)
            {
                SaveProjectPlace();
                if (WindowState == WindowState.Minimized) _settings.Save();
            }
            if (WindowState == WindowState.Minimized) return;

            double logicalW = WindowState == WindowState.Maximized ? RestoreBounds.Width : Width;
            double logicalH = WindowState == WindowState.Maximized ? RestoreBounds.Height : Height;
            double physX;
            double physY;

            if (WindowState == WindowState.Normal && TryGetPhysicalNormalRect(out var curPx))
            {
                physX = curPx.X;
                physY = curPx.Y;
            }
            else if (_lastNormalBoundsPx is Rect lastPx)
            {
                physX = lastPx.X;
                physY = lastPx.Y;
            }
            else
            {
                var fallback = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
                var dpi = VisualTreeHelper.GetDpi(this);
                double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                physX = Math.Round(fallback.X * sx);
                physY = Math.Round(fallback.Y * sy);
            }

            var b = new Rect(physX, physY, logicalW, logicalH);
            if (ShutdownCoordinator.ShouldSaveWindowBounds(WindowState, b))
            {
                _settings.WinX = b.X; _settings.WinY = b.Y;
                _settings.WinW = b.Width; _settings.WinH = b.Height;
                _settings.WinMax = WindowState == WindowState.Maximized;
                _settings.Save();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("MainWindow.SaveWindowBounds", "Failed saving window bounds", ex);
        }
    }

    void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
