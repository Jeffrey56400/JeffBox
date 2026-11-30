using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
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
    readonly bool _launchedWithExternalFiles;
    readonly ShutdownCoordinator _shutdown = new();
    readonly CancellationTokenSource _lifecycleCts = new();

    static string AppVersion =>
        typeof(MainWindow).Assembly.GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "1.1.0";

    bool _mdCloseConfirmed;

    public ICommand SwitchTodoCommand { get; }
    public ICommand SwitchMdCommand { get; }
    public ICommand SwitchLaunchCommand { get; }

    public MainWindow()
    {
        _settings = AppSettings.Current;
        Loc.Init(_settings.Language);
        Theme.Apply(_settings.Theme);

        SwitchTodoCommand = new RelayCommand(() => SwitchTool(ToolTab.Todo));
        SwitchMdCommand = new RelayCommand(() => SwitchTool(ToolTab.Md));
        SwitchLaunchCommand = new RelayCommand(() => SwitchTool(ToolTab.Launch));

        InitializeComponent();
        Views.ThemeDialog.EnsureOwnerVisible = ShowFromTray;
        if (System.Windows.Application.Current is { } app)
            app.SessionEnding += App_SessionEnding;

        InitTodo();

        if (App.PendingOpenFiles.Count > 0)
        {
            // 双击 .md / "打开方式" 直接启动本应用：进入笔记工具的阅读模式
            _launchedWithExternalFiles = true;
            _shownOnce = true;
            var files = App.PendingOpenFiles.ToArray();
            App.PendingOpenFiles.Clear();
            SwitchTool(ToolTab.Md);
            OpenExternalFiles(files);
        }
        else if (App.StartMinimized)
        {
            // 静默启动只记住页签与导航选中态，延迟实例化工具页并跳过不必要渲染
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

        // 三存储写盘失败 → 托盘警告（节流）；静态事件，OnClosed 里取消订阅
        TodoStorage.SaveFailed += OnStorageSaveFailed;
        AppSettings.SaveFailed += OnStorageSaveFailed;
        LauncherStorage.SaveFailed += OnStorageSaveFailed;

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

        // 托盘 + 全局快捷键
        _hwnd = new WindowInteropHelper(this).Handle;
        _hookSource = HwndSource.FromHwnd(_hwnd);
        _hookSource?.AddHook(WndProc);
        InitDetailOnInit();
        RestoreWindowBounds();
        // 打开位置：鼠标屏居中 / 鼠标附近（设置项）。静默启动不定屏，等用户真正呼出再说
        if (!App.StartMinimized) ApplyOpenPosition();
        // 启动即恢复最大化时 OnStateChanged 早于实际尺寸，补偿边距要等布局后再算
        SizeChanged += (_, _) => FixMaximizedMargin();
        SystemIntegration.HealOnStartup(_settings.AutoStart, _settings.MdAssociate);
        InitTray();
        if (AppSettings.LastLoadFailed)
        {
            _trayTipShown = true;
            ShowTrayWarning(Loc.Get("Shell.SettingsCorruptTitle"), Loc.Get("Shell.SettingsCorruptMsg"));
        }
        if (TodoStorage.LastLoadFailed)
        {
            _trayTipShown = true;
            ShowTrayWarning(Loc.Get("DataCorruptTitle"), Loc.Get("DataCorruptHint"));
        }
        InitHotkeyBoxes();
        ApplyAllHotkeys();
        UpdateCloseTooltip();

        if (App.StartMinimized)
            _trayTipShown = true; // 静默启动不弹提示
        else
            _ = Dispatcher.BeginInvoke(() => _ = RunStartupPromptsIfReadyAsync(), DispatcherPriority.Loaded);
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

            // 上次备份导入被强杀 / 回滚有滞留：提示用户隔离目录与安全副本的位置（各路径已以 Error 级别写进日志）；
            // 用户确认后删标记与暂存目录，隔离目录与安全副本保留
            if (DataBackup.FindInterruptedImport() is { } interruptedImport &&
                await Views.ThemeDialog.ConfirmAsync(DataBackup.BuildInterruptedImportPrompt(interruptedImport),
                    okText: Loc.Get("Backup.ImportInterruptedAction")))
                DataBackup.ResolveInterruptedImport(interruptedImport);

            if (AppSettings.LastLoadFailed)
                await HandleSettingsCorruptionPromptAsync();

            if (TodoStorage.LastLoadFailed)
                await Views.ThemeDialog.AlertAsync(Loc.Get("DataCorruptTitle"), Loc.Get("DataCorruptHint"));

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
                    // 启动时用户拒绝了草稿恢复提示：本会话内首次进入笔记页不再重复询问（由 MdToolView 构造时消费）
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
        Loc.SetLang(_settings.Language);
        Theme.Apply(_settings.Theme);
        ApplyLanguage();
        ApplyAllHotkeys();
        SyncCloseBehavior();
        SyncLaunchHide();
        SyncMdAssoc();
        if (!_settings.FirstRunGuideShown)
            ShowFirstRunGuide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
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
                if (!_suppressSaveOnClose)
                    SaveWindowBounds();
                HideToTray(showTip: true);
                return;

            case CloseAction.PromptConfirm:
                e.Cancel = true;
                // WPF 在 OnClosing 返回前处于关闭中状态，直接 Show()/Close() 会抛 InvalidOperationException；
                // 排到本轮关闭流程结束后再显示窗口并弹出主题化确认框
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
                    SaveWindowBounds();
                return;
        }
    }

    void App_SessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _shutdown.ForceExit = _forceExit;
        _shutdown.MdCloseConfirmed = _mdCloseConfirmed;
        bool hasDirtyMd = _mdView is { IsDirty: true };
        if (hasDirtyMd)
            _mdView!.FlushDraft();
        if (!_suppressSaveOnClose)
        {
            SaveWindowBounds();
            FlushTodoOnClose();
            LauncherStorage.Flush();
            _settings.Save();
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
                break;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (System.Windows.Application.Current is { } app)
            app.SessionEnding -= App_SessionEnding;
        if (ReferenceEquals(Views.ThemeDialog.EnsureOwnerVisible?.Target, this))
            Views.ThemeDialog.EnsureOwnerVisible = null;
        TodoStorage.SaveFailed -= OnStorageSaveFailed;
        AppSettings.SaveFailed -= OnStorageSaveFailed;
        LauncherStorage.SaveFailed -= OnStorageSaveFailed;

        try { _lifecycleCts.Cancel(); }
        catch (ObjectDisposedException) { }
        _lifecycleCts.Dispose();

        if (!_suppressSaveOnClose)
        {
            FlushTodoOnClose();
            LauncherStorage.Flush();
            _settings.Save();
        }
        StopTodoTimers();
        DisposeTray();
        UnregisterAllHotkeys();
        base.OnClosed(e);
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
            if (IsWindowOrBehindShortcut(e.Key, Keyboard.Modifiers))
                e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && IsEventFromOpenDropdownOrPopup(e.OriginalSource as DependencyObject))
            return;

        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            HandleSettingsOverlayPreviewKeyDown(e);
            return;
        }

        if (TryHandleDetailKey(e)) return;
        if (DetailOverlay.Visibility == Visibility.Visible || MoveOverlay.Visibility == Visibility.Visible)
            return;

        if (TryHandleToolSwitchShortcut(e.Key, Keyboard.Modifiers))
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
        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (!IsDescendantOrOwnedPopup(focused, SettingsOverlay))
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

        if (IsWindowOrBehindShortcut(e.Key, Keyboard.Modifiers))
            e.Handled = true;
    }

    internal static bool IsWindowOrBehindShortcut(Key key, ModifierKeys mods)
    {
        if ((mods & ModifierKeys.Control) != 0)
        {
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

    // ---------- 窗口按钮 ----------

    void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void MaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        // 最大化 ⇄ 还原时切换按钮图标（E922 □ / E923 ❐）
        if (MaxBtnIcon != null)
            MaxBtnIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        FixMaximizedMargin();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        FixMaximizedMargin(newDpi);
        _tray?.ReloadIcon((uint)Math.Max(96, Math.Round(newDpi.PixelsPerInchX)));
    }

    /// <summary>
    /// WPF 最大化时窗口 HWND 比屏幕四边各大出一圈边框（SM_CXSIZEFRAME+SM_CXPADDEDBORDER），
    /// 内容从 HWND(0,0) 绘制，屏幕外的 8px 会被裁掉。按目标显示器 DPI 的系统指标给根布局加补偿边距。
    /// </summary>
    void FixMaximizedMargin(DpiScale? dpiOverride = null)
    {
        if (RootGrid == null) return;
        if (WindowState != WindowState.Maximized)
        {
            RootGrid.Margin = new Thickness(0);
            return;
        }
        var dpi = dpiOverride ?? VisualTreeHelper.GetDpi(this);
        uint dpiX = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchX));
        uint dpiY = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchY));
        int cxFrame = Native.GetSystemMetricsForDpiSafe(32, dpiX);   // SM_CXSIZEFRAME
        int cyFrame = Native.GetSystemMetricsForDpiSafe(33, dpiY);   // SM_CYSIZEFRAME
        int padded = Native.GetSystemMetricsForDpiSafe(92, dpiX);    // SM_CXPADDEDBORDER
        RootGrid.Margin = WindowBounds.ComputeMaximizedMargin(cxFrame, cyFrame, padded, dpi.DpiScaleX, dpi.DpiScaleY);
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

    void SwitchTool(ToolTab tab)
    {
        if (ToolHost == null) return;
        var changing = tab != _tab;
        _tab = tab;
        // 同步左侧导航选中态：程序化切换（打开MD/热键直达/上次工具恢复）不会自动勾选，
        // 不同步会导致导航高亮停留在待办、内容却是其他工具页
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
            Title = Loc.Get("AppTitle"); // MD 页会带文件名，切走时复位

        TodoView.Visibility = tab == ToolTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        if (_mdView != null) _mdView.Visibility = tab == ToolTab.Md ? Visibility.Visible : Visibility.Collapsed;
        if (_launchView != null) _launchView.Visibility = tab == ToolTab.Launch ? Visibility.Visible : Visibility.Collapsed;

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
                return ext is ".md" or ".markdown" or ".txt";
            });
            if (md == null) return;
            e.Handled = true;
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

    // ---------- 窗口状态持久化 ----------

    /// <summary>
    /// 按设置把窗口挪到鼠标处：screen=鼠标所在显示器工作区居中，near=以鼠标为中心。
    /// 按目标屏幕 DPI 换算物理尺寸后再夹回工作区，保证跨混合 DPI 显示器不溢出、不压任务栏。
    /// </summary>
    void ApplyOpenPosition()
    {
        var mode = _settings.OpenPosition;
        if (mode != "screen" && mode != "near") return;
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            if (!Native.GetCursorPos(out var pt)) return;
            var mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>(),
            };
            if (!Native.GetMonitorInfo(mon, ref mi)) return;
            var work = mi.rcWork;
            if (work.right <= work.left || work.bottom <= work.top) return;

            // 记住的是最大化：先还原、挪屏、再最大化（最大化会落在窗口所在的那块屏）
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

            if (wasMax) WindowState = WindowState.Maximized;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MainWindow.ApplyOpenPosition", "Failed applying open position", ex);
        }
    }

    void RestoreWindowBounds()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var workAreas = new List<Rect>();
        Rect primaryWork = SystemParameters.WorkArea;
        foreach (var m in Native.EnumMonitorInfos())
        {
            var r = new Rect(
                m.WorkArea.left / sx,
                m.WorkArea.top / sy,
                (m.WorkArea.right - m.WorkArea.left) / sx,
                (m.WorkArea.bottom - m.WorkArea.top) / sy);
            workAreas.Add(r);
            if (m.IsPrimary)
                primaryWork = r;
        }
        if (workAreas.Count == 0)
            workAreas.Add(primaryWork);

        bool hasSaved = !double.IsNaN(_settings.WinX) && !double.IsNaN(_settings.WinY) &&
                        !double.IsNaN(_settings.WinW) && !double.IsNaN(_settings.WinH);
        if (hasSaved || _settings.WinMax)
        {
            var resolved = WindowBounds.ResolveRestoreBounds(
                _settings.WinX, _settings.WinY, _settings.WinW, _settings.WinH,
                MinWidth, MinHeight, Width, Height, workAreas, primaryWork);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = resolved.Bounds.Left;
            Top = resolved.Bounds.Top;
            Width = resolved.Bounds.Width;
            Height = resolved.Bounds.Height;
        }
        if (_settings.WinMax)
            WindowState = WindowState.Maximized;
    }

    void SaveWindowBounds()
    {
        try
        {
            if (WindowState == WindowState.Minimized) return;
            // 最大化的窗口用 RestoreBounds 记住还原尺寸
            var b = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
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
