using System.Windows.Controls;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    bool _hwUiSyncing;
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

    void SyncHwMonitorToggleControl()
    {
        if (SetHwMonitorCheck == null) return;
        _hwUiSyncing = true;
        try
        {
            if (SetHwMonitorCheck.IsChecked != _settings.HwMonitorEnabled)
                SetHwMonitorCheck.IsChecked = _settings.HwMonitorEnabled;
        }
        finally
        {
            _hwUiSyncing = false;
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
        if (_hwMonitorShutDown)
            return;

        if (!_settings.HwMonitorEnabled)
        {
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
                _hwMonitorWindow = win;
                createdWindow = true;
            }

            var anchor = MonitorPlacement.ParseAnchor(_settings.HwMonitorAnchor);
            bool vertical = string.Equals(_settings.HwMonitorLayout, "vertical", StringComparison.OrdinalIgnoreCase);
            win.ApplyConfig(
                _settings.HwMonitorDevice,
                anchor,
                _settings.HwMonitorOffsetX,
                _settings.HwMonitorOffsetY,
                _settings.HwMonitorOpacity,
                vertical);

            if (createdWindow || !win.IsVisible)
            {
                win.Show();
                win.EnsureTopmost();
                win.Reposition();
            }

            int intervalMs = Math.Clamp(_settings.HwMonitorIntervalMs, 500, 10000);
            var svc = _hwMonitorService;
            if (svc == null)
            {
                svc = new HardwareMonitorService();
                svc.Updated += OnHwMonitorMetricsUpdated;
                _hwMonitorService = svc;
                _hwMonitorAppliedIntervalMs = intervalMs;
                svc.Start(intervalMs);
            }
            else if (!svc.IsRunning)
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

        _hwMonitorWindow!.Closed -= OnHwMonitorWindowClosed;
        _hwMonitorWindow = null;

        if (!_hwMonitorShutDown)
        {
            // 外部 WM_CLOSE 关闭悬浮窗时联动停止后台采样服务，避免空转采样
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
            snapshot.VramUsagePercent);

        _hwSensorStatusCustomOverride = false;
        _hwSensorStatusText = FormatHwMonitorSensorStatus(snapshot);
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
            _hwUiSyncing = false;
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
        _hwMonitorShutDown = true;

        _hwSettingsSaveTimer?.Stop();
        _hwSettingsSavePending = false;

        StopAndDisposeHwMonitorRuntime(clearSensorStatus: false, waitForExit: true);
        HwMonitorShutdownHook?.Invoke();
    }

    /// <summary>格式化设置页传感器诊断状态文本（随语言切换实时本地化）。</summary>
    internal static string FormatHwMonitorSensorStatus(HardwareSnapshot snapshot)
    {
        bool zh = Loc.Lang == "zh";
        string cpuPart = !string.IsNullOrWhiteSpace(snapshot.CpuTempSource)
            ? (zh ? $"CPU 温度: {snapshot.CpuTempSource}" : $"CPU Temp: {snapshot.CpuTempSource}")
            : (zh ? "CPU 温度: 不可用（需系统驱动或 HWiNFO）" : "CPU Temp: N/A (driver or HWiNFO needed)");
        string gpuPart = !string.IsNullOrWhiteSpace(snapshot.GpuSource)
            ? $"GPU: {snapshot.GpuSource}"
            : (zh ? "GPU: 不可用" : "GPU: N/A");
        return Loc.F("Shell.HwMonitorSensorStatusFmt", $"{cpuPart} / {gpuPart}");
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
            _hwSensorStatusText = FormatHwMonitorSensorStatus(_lastHwSnapshot.Value);

        SetHwSensorStatusText.Text = string.IsNullOrWhiteSpace(_hwSensorStatusText)
            ? Loc.Get("Shell.HwMonitorDefaultHint")
            : _hwSensorStatusText;
        SetHwSensorStatusText.ToolTip = !_hwSensorStatusCustomOverride &&
            _lastHwSnapshot is { GpuName: { Length: > 0 } gpuName }
            ? gpuName
            : null;
    }
}
