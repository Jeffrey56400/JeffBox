using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    bool _hwMonitorUiReady;
    bool _hwUiSyncing;
    bool _hwMonitorDragUnlocked;
    bool _hwMonitorShutDown;
    bool _hwSensorStatusCustomOverride;
    int _hwMonitorAppliedIntervalMs;
    string? _hwSensorStatusText;
    HardwareSnapshot? _lastHwSnapshot;
    Views.HardwareMonitorWindow? _hwMonitorWindow;
    HardwareMonitorService? _hwMonitorService;
    ComboBoxItem? _hwDisconnectedScreenItem;
    DispatcherTimer? _hwSettingsSaveTimer;
    bool _hwSettingsSavePending;
    Task _hwDisposeTask = Task.CompletedTask;

    /// <summary>测试/集成扩展点：SyncHwMonitorFromSettings 被调用时的通知回调</summary>
    internal Action? HwMonitorSyncHook;
    /// <summary>测试/集成扩展点：RepositionHwMonitor 被调用时的通知回调</summary>
    internal Action? HwMonitorRepositionHook;
    /// <summary>测试/集成扩展点：ShutdownHwMonitor 被调用时的通知回调</summary>
    internal Action? HwMonitorShutdownHook;
    /// <summary>测试/集成扩展点：临时解锁拖动模式变化时的通知回调</summary>
    internal Action<bool>? HwMonitorDragUnlockHook;
    /// <summary>测试/集成扩展点：字号变更同步到悬浮窗时的通知回调</summary>
    internal Action<double>? HwMonitorFontSizeHook;
    /// <summary>测试/集成扩展点：指标显隐变更同步到悬浮窗时的通知回调</summary>
    internal Action? HwMonitorVisibilityHook;
    /// <summary>测试/集成扩展点：退出临时解锁拖动后将前台焦点从悬浮窗归还给主窗口的通知回调</summary>
    internal Action? HwMonitorFocusRestoredHook;

    public bool IsHwMonitorDragUnlocked => _hwMonitorDragUnlocked;
    internal Views.HardwareMonitorWindow? HwMonitorWindow => _hwMonitorWindow;
    internal HardwareMonitorService? HwMonitorService => _hwMonitorService;
    internal HardwareSnapshot? LastHwMonitorSnapshot => _lastHwSnapshot;
    internal Task PendingHwMonitorDisposeTask => _hwDisposeTask;
    internal bool HasPendingHwSettingsSave => _hwSettingsSavePending;

    void InitHwMonitor()
    {
        RefreshHwMonitorScreenList();
        SyncHwMonitorSettingsUi();
        SyncHwMonitorTrayCheck();
        SyncHwMonitorFromSettings();
    }

    void ScheduleHwSettingsSave()
    {
        _hwSettingsSavePending = true;
        if (_hwMonitorShutDown || Dispatcher.HasShutdownStarted)
        {
            FlushPendingHwSettingsSave();
            return;
        }
        if (_hwSettingsSaveTimer == null)
        {
            _hwSettingsSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250),
            };
            _hwSettingsSaveTimer.Tick += (_, _) => FlushPendingHwSettingsSave();
        }
        _hwSettingsSaveTimer.Stop();
        _hwSettingsSaveTimer.Start();
    }

    internal void FlushPendingHwSettingsSave()
    {
        _hwSettingsSaveTimer?.Stop();
        if (!_hwSettingsSavePending)
            return;
        _hwSettingsSavePending = false;
        if (!_suppressSaveOnClose)
            _settings.Save();
    }

    void SaveHwSettingsNow()
    {
        _hwSettingsSaveTimer?.Stop();
        _hwSettingsSavePending = false;
        _settings.Save();
    }

    /// <summary>切换独立硬件监控悬浮窗开关（全局快捷键 / 托盘菜单共用入口）</summary>
    public void ToggleHwMonitor()
    {
        SetHwMonitorEnabled(!_settings.HwMonitorEnabled);
    }

    internal void SetHwMonitorEnabled(bool enabled)
    {
        if (!enabled && _hwMonitorDragUnlocked)
            SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);

        if (_settings.HwMonitorEnabled == enabled)
        {
            SyncHwMonitorToggleControl();
            SyncHwMonitorTrayCheck();
            return;
        }
        _settings.HwMonitorEnabled = enabled;
        SaveHwSettingsNow();
        SyncHwMonitorToggleControl();
        SyncHwMonitorTrayCheck();
        SyncHwMonitorFromSettings();
    }

    /// <summary>切换悬浮窗临时解锁拖动定位模式；解锁时若监控尚未开启则自动启用悬浮窗。</summary>
    public void SetHwMonitorDragUnlock(bool unlocked) =>
        SetHwMonitorDragUnlock(unlocked, restoreFocusIfOverlayActive: !unlocked);

    internal void SetHwMonitorDragUnlock(bool unlocked, bool restoreFocusIfOverlayActive)
    {
        if (unlocked && _hwMonitorShutDown)
            return;

        if (unlocked && !_settings.HwMonitorEnabled)
        {
            SetHwMonitorEnabled(true);
        }
        else if (unlocked && _hwMonitorWindow == null)
        {
            SyncHwMonitorFromSettings();
        }

        bool wasUnlocked = _hwMonitorDragUnlocked || _hwMonitorWindow is { IsDragUnlocked: true };
        bool wasOverlayActive = false;
        if (!unlocked && restoreFocusIfOverlayActive && wasUnlocked && _hwMonitorWindow is { } activeOverlay)
        {
            IntPtr ovHwnd = activeOverlay.WindowHandle;
            wasOverlayActive = activeOverlay.IsActive ||
                (ovHwnd != IntPtr.Zero &&
                 (Native.GetForegroundWindow() == ovHwnd || Native.GetActiveWindow() == ovHwnd));
        }

        bool changed = _hwMonitorDragUnlocked != unlocked;
        _hwMonitorDragUnlocked = unlocked;
        UpdateHwMonitorDragUnlockUi();
        if (changed)
            ApplyHwMonitorDragUnlockToWindow(unlocked);
        else if (!unlocked && _hwMonitorWindow is { IsDragUnlocked: true } w)
            w.SetDragUnlockMode(false);

        if (!unlocked && restoreFocusIfOverlayActive && wasOverlayActive)
            RestoreFocusFromHwMonitorOverlay();
    }

    void RestoreFocusFromHwMonitorOverlay()
    {
        if (_hwMonitorShutDown || _shutdown.IsClosingCommitted || Dispatcher.HasShutdownStarted)
            return;
        if (!IsVisible || WindowState == WindowState.Minimized)
            return;

        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(this).Handle;

        Activate();
        if (_hwnd != IntPtr.Zero)
        {
            Native.SetForegroundWindow(_hwnd);
            if (Native.GetActiveWindow() != _hwnd)
                Native.SetActiveWindow(_hwnd);
        }
        HwMonitorFocusRestoredHook?.Invoke();
    }

    void UpdateHwMonitorDragUnlockUi()
    {
        if (SetHwDragUnlockBtn != null)
        {
            var text = Loc.Get(_hwMonitorDragUnlocked ? "Shell.HwMonitorDragLock" : "Shell.HwMonitorDragUnlock");
            SetHwDragUnlockBtn.Content = text;
            AutomationProperties.SetName(SetHwDragUnlockBtn, text);
            var styleKey = _hwMonitorDragUnlocked ? "HwDragUnlockActiveBtn" : "ChipBtn";
            if (TryFindResource(styleKey) is Style style)
                SetHwDragUnlockBtn.Style = style;
        }
        if (SetHwDragHintText != null)
        {
            SetHwDragHintText.Text = Loc.Get("Shell.HwMonitorDragHint");
            SetHwDragHintText.Visibility = _hwMonitorDragUnlocked ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    internal static HwMetricMask BuildHwMonitorMetricMask(AppSettings settings)
    {
        var mask = HwMetricMask.None;
        if (settings.HwMonitorShowCpu) mask |= HwMetricMask.Cpu;
        if (settings.HwMonitorShowGpu) mask |= HwMetricMask.Gpu;
        if (settings.HwMonitorShowRam) mask |= HwMetricMask.Ram;
        if (settings.HwMonitorShowVram) mask |= HwMetricMask.Vram;
        if (settings.HwMonitorShowNet) mask |= HwMetricMask.Net;
        if (settings.HwMonitorShowDisk) mask |= HwMetricMask.Disk;
        return mask == HwMetricMask.None ? HwMetricMask.Cpu : mask;
    }

    void SyncHwMonitorEnabledMetrics()
    {
        if (_hwMonitorService == null) return;
        var mask = BuildHwMonitorMetricMask(_settings);
        if (_hwMonitorService.EnabledMetrics != mask)
            _hwMonitorService.SetEnabledMetrics(mask);
    }

    void OnHwMonitorDragUnlockExitRequested() => SetHwMonitorDragUnlock(false);

    void ApplyHwMonitorDragUnlockToWindow(bool unlocked)
    {
        _hwMonitorWindow?.SetDragUnlockMode(unlocked);
        HwMonitorDragUnlockHook?.Invoke(unlocked);
    }

    void ApplyHwMonitorFontSizeToWindow(double fontSize)
    {
        _hwMonitorWindow?.SetFontSize(fontSize);
        HwMonitorFontSizeHook?.Invoke(fontSize);
    }

    void ApplyHwMonitorVisibilityToWindow()
    {
        _hwMonitorWindow?.SetVisibleMetrics(
            _settings.HwMonitorShowCpu,
            _settings.HwMonitorShowGpu,
            _settings.HwMonitorShowRam,
            _settings.HwMonitorShowVram,
            _settings.HwMonitorShowNet,
            _settings.HwMonitorShowDisk);
        SyncHwMonitorEnabledMetrics();
        RefreshHwMonitorSensorStatusText();
        HwMonitorVisibilityHook?.Invoke();
    }

    /// <summary>悬浮窗拖动结束后提交新目标显示器与自定义像素偏移，持久化并刷新设置 UI。</summary>
    internal void OnHwMonitorDragPositionCommitted(string deviceName, int offsetX, int offsetY)
    {
        _settings.HwMonitorDevice = deviceName ?? "";
        _settings.HwMonitorAnchor = "custom";
        _settings.HwMonitorOffsetX = offsetX;
        _settings.HwMonitorOffsetY = offsetY;
        AppSettings.Normalize(_settings);
        SaveHwSettingsNow();

        bool prevSyncing = _hwUiSyncing;
        _hwUiSyncing = true;
        try
        {
            RefreshHwMonitorScreenList();
            SyncHwMonitorSettingsUi();
        }
        finally
        {
            _hwUiSyncing = prevSyncing;
        }
    }

    void SyncHwMonitorToggleControl()
    {
        if (SetHwMonitorCheck == null) return;
        bool prevSyncing = _hwUiSyncing;
        _hwUiSyncing = true;
        try
        {
            if (SetHwMonitorCheck.IsChecked != _settings.HwMonitorEnabled)
                SetHwMonitorCheck.IsChecked = _settings.HwMonitorEnabled;
        }
        finally
        {
            _hwUiSyncing = prevSyncing;
        }
    }

    void SyncHwMonitorTrayCheck()
    {
        if (_trayHwMonitorItem != null)
            _trayHwMonitorItem.IsChecked = _settings.HwMonitorEnabled;
    }

    /// <summary>
    /// 按当前 _settings 同步硬件监控悬浮窗启停、采样间隔、外观与定位。
    /// 关闭状态下绝不实例化悬浮窗与采集服务（零 CPU、零额外窗口）。
    /// </summary>
    void SyncHwMonitorFromSettings()
    {
        if (Presenting) return;
        if (_hwMonitorShutDown)
            return;

        if (!_settings.HwMonitorEnabled)
        {
            if (_hwMonitorDragUnlocked)
                SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);
            StopAndDisposeHwMonitorRuntime(clearSensorStatus: true);
            HwMonitorSyncHook?.Invoke();
            return;
        }

        try
        {
            var win = _hwMonitorWindow;
            bool createdWindow = false;
            if (win == null)
            {
                win = new Views.HardwareMonitorWindow();
                win.Closed += OnHwMonitorWindowClosed;
                win.DragPositionCommitted += OnHwMonitorDragPositionCommitted;
                win.DragUnlockExitRequested += OnHwMonitorDragUnlockExitRequested;
                _hwMonitorWindow = win;
                createdWindow = true;
            }

            var anchor = MonitorPlacement.ParseAnchor(_settings.HwMonitorAnchor);
            bool vertical = string.Equals(_settings.HwMonitorLayout, "vertical", StringComparison.OrdinalIgnoreCase);
            win.SetTrends(_settings.HwMonitorShowTrends && !_settings.LowPowerMode);
            win.ApplyConfig(
                _settings.HwMonitorDevice,
                anchor,
                _settings.HwMonitorOffsetX,
                _settings.HwMonitorOffsetY,
                _settings.HwMonitorOpacity,
                vertical,
                _settings.HwMonitorFontSize,
                _settings.HwMonitorShowCpu,
                _settings.HwMonitorShowGpu,
                _settings.HwMonitorShowRam,
                _settings.HwMonitorShowVram,
                _settings.HwMonitorShowNet,
                _settings.HwMonitorShowDisk);
            if (_hwMonitorDragUnlocked && !win.IsDragUnlocked)
                win.SetDragUnlockMode(true);

            if (createdWindow || !win.IsVisible)
            {
                win.Show();
                win.EnsureTopmost();
                win.Reposition();
            }

            int intervalMs = Math.Clamp(_settings.HwMonitorIntervalMs, 500, 10000);
            var metricMask = BuildHwMonitorMetricMask(_settings);
            var svc = _hwMonitorService;
            if (svc == null)
            {
                svc = new HardwareMonitorService();
                svc.SetEnabledMetrics(metricMask);
                svc.Updated += OnHwMonitorMetricsUpdated;
                _hwMonitorService = svc;
                _hwMonitorAppliedIntervalMs = intervalMs;
                svc.Start(intervalMs);
            }
            else
            {
                if (svc.EnabledMetrics != metricMask)
                    svc.SetEnabledMetrics(metricMask);

                if (!svc.IsRunning)
                {
                    _hwMonitorAppliedIntervalMs = intervalMs;
                    svc.Start(intervalMs);
                }
                else if (_hwMonitorAppliedIntervalMs != intervalMs)
                {
                    _hwMonitorAppliedIntervalMs = intervalMs;
                    svc.SetInterval(intervalMs);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("MainWindow.HwMonitor", "Failed to synchronize hardware monitor overlay", ex);
        }

        HwMonitorSyncHook?.Invoke();
    }

    void OnHwMonitorWindowClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_hwMonitorWindow, sender))
            return;

        var closedWin = _hwMonitorWindow!;
        closedWin.Closed -= OnHwMonitorWindowClosed;
        closedWin.DragPositionCommitted -= OnHwMonitorDragPositionCommitted;
        closedWin.DragUnlockExitRequested -= OnHwMonitorDragUnlockExitRequested;
        _hwMonitorWindow = null;

        if (_hwMonitorDragUnlocked)
            SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);

        if (!_hwMonitorShutDown)
        {
            _settings.HwMonitorEnabled = false;
            SaveHwSettingsNow();
            SyncHwMonitorToggleControl();
            SyncHwMonitorTrayCheck();
            // External closes also stop sampling.
            StopAndDisposeHwMonitorRuntime(clearSensorStatus: true, waitForExit: false);
        }
    }

    void OnHwMonitorMetricsUpdated(HardwareSnapshot snapshot)
    {
        if (_hwMonitorShutDown) return;
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        if (Dispatcher.CheckAccess())
        {
            ApplyHwMonitorSnapshotOnUi(snapshot);
        }
        else
        {
            _ = Dispatcher.BeginInvoke(() => ApplyHwMonitorSnapshotOnUi(snapshot), DispatcherPriority.Normal);
        }
    }

    void ApplyHwMonitorSnapshotOnUi(HardwareSnapshot snapshot)
    {
        if (_hwMonitorShutDown || !_settings.HwMonitorEnabled) return;

        _lastHwSnapshot = snapshot;
        _hwMonitorWindow?.UpdateMetrics(
            snapshot.CpuUsagePercent,
            snapshot.CpuTempCelsius,
            snapshot.GpuUsagePercent,
            snapshot.GpuTempCelsius,
            snapshot.MemoryUsagePercent,
            snapshot.VramUsagePercent,
            snapshot.NetDownBytesPerSec,
            snapshot.NetUpBytesPerSec,
            snapshot.DiskUsagePercent, snapshot.DiskSource);

        _hwSensorStatusCustomOverride = false;
        _hwSensorStatusText = FormatHwMonitorSensorStatus(snapshot, BuildHwMonitorMetricMask(_settings));
        RefreshHwMonitorSensorStatusText();
    }

    /// <summary>
    /// 显示器拓扑变化（WM_DISPLAYCHANGE）或系统休眠恢复（WM_POWERBROADCAST）后重算悬浮窗定位并确保采样恢复。
    /// </summary>
    void RepositionHwMonitor()
    {
        if (!_hwMonitorShutDown && _settings.HwMonitorEnabled)
        {
            try
            {
                if (_hwMonitorWindow != null)
                {
                    _hwMonitorWindow.Reposition();
                    _hwMonitorWindow.EnsureTopmost();
                }

                if (_hwMonitorService != null)
                {
                    int intervalMs = Math.Clamp(_settings.HwMonitorIntervalMs, 500, 10000);
                    _hwMonitorAppliedIntervalMs = intervalMs;
                    SyncHwMonitorEnabledMetrics();
                    if (_hwMonitorService.IsRunning)
                        _hwMonitorService.SetInterval(intervalMs);
                    else
                        _hwMonitorService.Start(intervalMs);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("MainWindow.HwMonitor", "Failed to reposition hardware monitor overlay", ex);
            }
        }
        HwMonitorRepositionHook?.Invoke();
    }

    /// <summary>
    /// 刷新设置页的目标显示器下拉列表：默认首项为「主显示器 (自动)」，其余项来自 MonitorPlacement.EnumerateMonitors()。
    /// </summary>
    void RefreshHwMonitorScreenList()
    {
        try
        {
            var monitors = MonitorPlacement.EnumerateMonitors();
            bool zh = Loc.Lang == "zh";
            var items = new List<(string DeviceName, string Label)>(monitors.Count);
            for (int i = 0; i < monitors.Count; i++)
            {
                var m = monitors[i];
                items.Add((m.DeviceName, m.FormatLabel(zh)));
            }
            PopulateHwMonitorScreenList(items);
        }
        catch (Exception ex)
        {
            AppLog.Warn("MainWindow.HwMonitor", "Failed to enumerate displays for hardware monitor settings", ex);
            PopulateHwMonitorScreenList(null);
        }
    }

    internal void PopulateHwMonitorScreenList(IReadOnlyList<(string DeviceName, string Label)>? displays)
    {
        if (SetHwMonitorScreenCombo == null) return;
        bool prevSyncing = _hwUiSyncing;
        _hwUiSyncing = true;
        try
        {
            SetHwMonitorScreenCombo.Items.Clear();
            _hwDisconnectedScreenItem = null;
            SetHwMonitorScreenCombo.Items.Add(new ComboBoxItem
            {
                Content = Loc.Get("Shell.HwMonitorScreenPrimaryAuto"),
                Tag = "",
            });

            bool savedFound = string.IsNullOrWhiteSpace(_settings.HwMonitorDevice);
            if (displays != null)
            {
                foreach (var (deviceName, label) in displays)
                {
                    if (string.IsNullOrWhiteSpace(deviceName)) continue;
                    if (!savedFound && string.Equals(deviceName, _settings.HwMonitorDevice, StringComparison.OrdinalIgnoreCase))
                        savedFound = true;
                    SetHwMonitorScreenCombo.Items.Add(new ComboBoxItem
                    {
                        Content = string.IsNullOrWhiteSpace(label) ? deviceName : label,
                        Tag = deviceName,
                    });
                }
            }

            if (!savedFound && !string.IsNullOrWhiteSpace(_settings.HwMonitorDevice))
            {
                _hwDisconnectedScreenItem = new ComboBoxItem
                {
                    Content = Loc.F("Shell.HwMonitorScreenDisconnectedFmt", _settings.HwMonitorDevice),
                    Tag = _settings.HwMonitorDevice,
                };
                SetHwMonitorScreenCombo.Items.Add(_hwDisconnectedScreenItem);
            }

            SelectHwMonitorScreenByDevice(_settings.HwMonitorDevice);
        }
        finally
        {
            _hwUiSyncing = prevSyncing;
        }
    }

    void SelectHwMonitorScreenByDevice(string? deviceName)
    {
        if (SetHwMonitorScreenCombo == null || SetHwMonitorScreenCombo.Items.Count == 0) return;
        int matchIdx = 0;
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            for (int i = 1; i < SetHwMonitorScreenCombo.Items.Count; i++)
            {
                if (SetHwMonitorScreenCombo.Items[i] is ComboBoxItem item &&
                    item.Tag is string tag &&
                    string.Equals(tag, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    matchIdx = i;
                    break;
                }
            }
        }
        if (SetHwMonitorScreenCombo.SelectedIndex != matchIdx)
            SetHwMonitorScreenCombo.SelectedIndex = matchIdx;
    }

    void StopAndDisposeHwMonitorRuntime(bool clearSensorStatus, bool waitForExit = false)
    {
        var svc = _hwMonitorService;
        _hwMonitorService = null;
        _hwMonitorAppliedIntervalMs = 0;
        if (svc != null)
        {
            try
            {
                // UI 线程仅同步解绑与 Stop()（不竞争 _sampleGate，立即将 IsRunning 置为 false），
                // 将可能等待在途 WMI/PDH/NVML 的 Dispose() 投递到后台线程，绝不卡死主界面。
                svc.Updated -= OnHwMonitorMetricsUpdated;
                svc.Stop();
            }
            catch (Exception ex)
            {
                AppLog.Warn("MainWindow.HwMonitor", "Failed to stop HardwareMonitorService", ex);
            }

            var prevDispose = _hwDisposeTask;
            _hwDisposeTask = Task.Run(() =>
            {
                try { prevDispose.Wait(TimeSpan.FromSeconds(3)); } catch { }
                try
                {
                    svc.Dispose();
                }
                catch (Exception ex)
                {
                    AppLog.Warn("MainWindow.HwMonitor", "Failed to dispose HardwareMonitorService", ex);
                }
            });
        }

        if (waitForExit)
        {
            try { _hwDisposeTask.Wait(TimeSpan.FromMilliseconds(350)); }
            catch { }
        }

        var win = _hwMonitorWindow;
        _hwMonitorWindow = null;
        if (win != null)
        {
            try
            {
                win.Closed -= OnHwMonitorWindowClosed;
                win.DragPositionCommitted -= OnHwMonitorDragPositionCommitted;
                win.DragUnlockExitRequested -= OnHwMonitorDragUnlockExitRequested;
                if (win.IsDragUnlocked)
                    win.SetDragUnlockMode(false);
                win.Close();
            }
            catch (Exception ex)
            {
                AppLog.Warn("MainWindow.HwMonitor", "Failed to close HardwareMonitorWindow", ex);
            }
        }

        if (clearSensorStatus)
        {
            _lastHwSnapshot = null;
            _hwSensorStatusCustomOverride = false;
            _hwSensorStatusText = null;
            RefreshHwMonitorSensorStatusText();
        }
    }

    /// <summary>主窗口关闭或外部退出请求时释放硬件监控服务与独立悬浮窗（幂等）。</summary>
    void ShutdownHwMonitor()
    {
        if (_hwMonitorShutDown) return;
        SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);
        _hwMonitorShutDown = true;

        _hwSettingsSaveTimer?.Stop();
        _hwSettingsSavePending = false;

        StopAndDisposeHwMonitorRuntime(clearSensorStatus: false, waitForExit: true);
        HwMonitorShutdownHook?.Invoke();
    }

    /// <summary>格式化设置页传感器诊断状态文本（随语言切换与启用指标实时本地化；已隐藏指标自动省略）。</summary>
    internal static string FormatHwMonitorSensorStatus(
        HardwareSnapshot snapshot,
        HwMetricMask enabledMetrics = HwMetricMask.All)
    {
        bool zh = Loc.Lang == "zh";
        var parts = new List<string>(3);

        if ((enabledMetrics & HwMetricMask.Cpu) != 0)
        {
            parts.Add(!string.IsNullOrWhiteSpace(snapshot.CpuTempSource)
                ? (zh ? $"CPU 温度: {snapshot.CpuTempSource}" : $"CPU Temp: {snapshot.CpuTempSource}")
                : (zh ? "CPU 温度: 不可用（需系统驱动或 HWiNFO）" : "CPU Temp: N/A (driver or HWiNFO needed)"));
        }

        if ((enabledMetrics & (HwMetricMask.Gpu | HwMetricMask.Vram)) != 0)
        {
            parts.Add(!string.IsNullOrWhiteSpace(snapshot.GpuSource)
                ? $"GPU: {snapshot.GpuSource}"
                : (zh ? "GPU: 不可用" : "GPU: N/A"));
        }

        if ((enabledMetrics & HwMetricMask.Disk) != 0 && !string.IsNullOrWhiteSpace(snapshot.DiskSource))
        {
            parts.Add(zh ? $"磁盘: {snapshot.DiskSource}" : $"Disk: {snapshot.DiskSource}");
        }

        if (parts.Count == 0)
            return string.Empty;

        return Loc.F("Shell.HwMonitorSensorStatusFmt", string.Join(" / ", parts));
    }

    /// <summary>更新设置页中的传感器诊断/提示文本（传 null 或空串时回退至默认鼠标穿透提示）。</summary>
    internal void UpdateHwMonitorSensorStatus(string? statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText))
        {
            _lastHwSnapshot = null;
            _hwSensorStatusCustomOverride = false;
            _hwSensorStatusText = null;
        }
        else
        {
            _hwSensorStatusCustomOverride = true;
            _hwSensorStatusText = statusText.Trim();
        }
        RefreshHwMonitorSensorStatusText();
    }

    void RefreshHwMonitorSensorStatusText()
    {
        if (SetHwSensorStatusText == null) return;
        if (!_hwSensorStatusCustomOverride && _lastHwSnapshot.HasValue)
            _hwSensorStatusText = FormatHwMonitorSensorStatus(_lastHwSnapshot.Value, BuildHwMonitorMetricMask(_settings));

        SetHwSensorStatusText.Text = string.IsNullOrWhiteSpace(_hwSensorStatusText)
            ? Loc.Get("Shell.HwMonitorDefaultHint")
            : _hwSensorStatusText;
        bool showGpuInfo = _settings.HwMonitorShowGpu || _settings.HwMonitorShowVram;
        SetHwSensorStatusText.ToolTip = !_hwSensorStatusCustomOverride &&
            showGpuInfo &&
            _lastHwSnapshot is { GpuName: { Length: > 0 } gpuName }
            ? gpuName
            : null;
    }
}
