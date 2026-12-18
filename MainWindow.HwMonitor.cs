using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    bool _hwUiSyncing;
    string? _hwSensorStatusText;

    /// <summary>测试/集成扩展点：SyncHwMonitorFromSettings 被调用时的通知回调</summary>
    internal Action? HwMonitorSyncHook;
    /// <summary>测试/集成扩展点：RepositionHwMonitor 被调用时的通知回调</summary>
    internal Action? HwMonitorRepositionHook;
    /// <summary>测试/集成扩展点：ShutdownHwMonitor 被调用时的通知回调</summary>
    internal Action? HwMonitorShutdownHook;

    void InitHwMonitor()
    {
        RefreshHwMonitorScreenList();
        SyncHwMonitorSettingsUi();
        SyncHwMonitorTrayCheck();
        SyncHwMonitorFromSettings();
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
        _settings.Save();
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
    /// 集成阶段由 hw-integrator 接入 HardwareMonitorService 与 HardwareMonitorWindow。
    /// </summary>
    void SyncHwMonitorFromSettings()
    {
        HwMonitorSyncHook?.Invoke();
    }

    /// <summary>
    /// 显示器拓扑变化（WM_DISPLAYCHANGE）或系统休眠恢复（WM_POWERBROADCAST）后重算悬浮窗定位。
    /// 集成阶段由 hw-integrator 接入 HardwareMonitorWindow.Reposition() / MonitorPlacement。
    /// </summary>
    void RepositionHwMonitor()
    {
        HwMonitorRepositionHook?.Invoke();
    }

    /// <summary>
    /// 刷新设置页的目标显示器下拉列表。默认填入「主显示器 (自动)」；
    /// 集成阶段由 hw-integrator 接入 MonitorPlacement.EnumerateMonitors() 填入实时显示器列表。
    /// </summary>
    void RefreshHwMonitorScreenList()
    {
        PopulateHwMonitorScreenList(null);
    }

    internal void PopulateHwMonitorScreenList(IReadOnlyList<(string DeviceName, string Label)>? displays)
    {
        if (SetHwMonitorScreenCombo == null) return;
        _hwUiSyncing = true;
        try
        {
            SetHwMonitorScreenCombo.Items.Clear();
            SetHwMonitorScreenCombo.Items.Add(new ComboBoxItem
            {
                Content = Loc.Get("Shell.HwMonitorScreenPrimaryAuto"),
                Tag = "",
            });

            if (displays != null)
            {
                foreach (var (deviceName, label) in displays)
                {
                    if (string.IsNullOrWhiteSpace(deviceName)) continue;
                    SetHwMonitorScreenCombo.Items.Add(new ComboBoxItem
                    {
                        Content = string.IsNullOrWhiteSpace(label) ? deviceName : label,
                        Tag = deviceName,
                    });
                }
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

    /// <summary>主窗口关闭时释放硬件监控服务与独立悬浮窗。</summary>
    void ShutdownHwMonitor()
    {
        HwMonitorShutdownHook?.Invoke();
    }

    /// <summary>更新设置页中的传感器诊断/提示文本（传 null 或空串时回退至默认鼠标穿透提示）。</summary>
    internal void UpdateHwMonitorSensorStatus(string? statusText)
    {
        _hwSensorStatusText = string.IsNullOrWhiteSpace(statusText) ? null : statusText.Trim();
        RefreshHwMonitorSensorStatusText();
    }

    void RefreshHwMonitorSensorStatusText()
    {
        if (SetHwSensorStatusText == null) return;
        SetHwSensorStatusText.Text = string.IsNullOrWhiteSpace(_hwSensorStatusText)
            ? Loc.Get("Shell.HwMonitorDefaultHint")
            : _hwSensorStatusText;
    }
}
