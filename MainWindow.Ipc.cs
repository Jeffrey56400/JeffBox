using System.IO;
using System.Windows;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    readonly Queue<string> _openFileQueue = new();
    bool _drainingOpenQueue;

    /// <summary>视图忙（打开 / 另存为对话框、未保存确认、拖拽）时的重试间隔：等它结束后再继续出队</summary>
    static readonly TimeSpan OpenQueueBusyRetryDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 响应单实例 IPC 的 QUIT 指令（--quit / 安装器升级或卸载前优雅退出）：
    /// 刷回详情浮层未失焦编辑、笔记防抖草稿、待办与启动器挂起保存以及窗口位置/设置，
    /// 跳过交互式未保存弹窗（脏笔记已持久化至草稿库供下次启动恢复），关闭托盘与主窗并释放单实例互斥体退出进程。
    /// </summary>
    public void HandleExternalQuitRequest(bool shutdownApplication = true) =>
        TryHandleExternalQuitRequest(shutdownApplication);

    void PrepareSavedExit()
    {
        // Never start a second, unchecked save from Closing or Closed after the last verified flush.
        _suppressSaveOnClose = _forceExit = _mdCloseConfirmed = true;
        _mdView?.LeaveDraftOnDiskAtClose();
        _shutdown.PrepareForBackupRestart();
    }

    void CancelSavedExit()
    {
        _suppressSaveOnClose = _forceExit = _mdCloseConfirmed = false;
        _mdView?.ResetLeaveDraftOnDisk();
        _shutdown.ResetAfterBackupFailure();
    }

    internal bool TryHandleExternalQuitRequest(bool shutdownApplication)
    {
        if (_shutdown.IsClosingCommitted || _shutdown.IsConfirming || _suppressSaveOnClose || !ToolboxReadyToExit()) return false;
        try
        {
            if (IsVisible && WindowState != WindowState.Minimized) SaveWindowBounds();
            if (!TrySaveSession(allowProtected: true))
            {
                PresentStorageSaveFailure();
                return false;
            }
            CommitPendingUndo();
            if (!TodoStorage.LastLoadFailed && !TodoStorage.TryFlush().Success) return false;

            // Do not dismiss open dialogs until the recovery draft has reached disk.
            while (Views.ThemeDialog.TryHandleEscape()) { }
            PrepareSavedExit();
            if (IsLoaded || _hwnd != IntPtr.Zero)
            {
                Close();
                if (!_lifecycleCts.IsCancellationRequested)
                {
                    CancelSavedExit();
                    return false;
                }
            }
            else ShutdownHwMonitor();
            if (shutdownApplication && Application.Current is { } app)
            {
                if (ShutdownAppForTests is { } shutdownForTests) shutdownForTests();
                else app.Shutdown(0);
            }
            return true;
        }
        catch (Exception ex)
        {
            if (_suppressSaveOnClose && !_lifecycleCts.IsCancellationRequested) CancelSavedExit();
            AppLog.Error("MainWindow.QuitRequested", ex);
            return false;
        }
    }

    /// <summary>按顺序打开单个或多个外部 Markdown 文件（不在 UI 线程同步调用 File.Exists，避免离线 UNC 路径阻塞主界面）</summary>
    public void OpenExternalFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p))
                _openFileQueue.Enqueue(p);
        }
        if (!Presenting && !_drainingOpenQueue && _openFileQueue.Count > 0)
            _ = DrainOpenQueueAsync();
    }

    async Task DrainOpenQueueAsync()
    {
        _drainingOpenQueue = true;
        try
        {
            while (_openFileQueue.Count > 0 && !Presenting && !_shutdown.IsClosingCommitted)
            {
                var view = EnsureMdView();
                if (view.IsFileActionBusy)
                {
                    // 视图正被别的操作占用：不出队、不清队列，稍后再试
                    await Task.Delay(OpenQueueBusyRetryDelay);
                    continue;
                }

                var mdPath = _openFileQueue.Peek();
                var existsTask = Task.Run(() => File.Exists(mdPath));
                bool exists = existsTask.Wait(20) ? existsTask.Result : await existsTask;
                if (!exists)
                {
                    _openFileQueue.Dequeue();
                    continue;
                }

                // 再次检查等待异步探测期间视图是否变忙或窗口进入关闭
                if (Presenting || _shutdown.IsClosingCommitted) break;
                if (view.IsFileActionBusy)
                {
                    await Task.Delay(OpenQueueBusyRetryDelay);
                    continue;
                }

                CloseOverlaysBeforeToolSwitch();
                SwitchTool(ToolTab.Md);
                _openFileQueue.Dequeue();
                if (!await view.OpenExternalAsync(mdPath))
                {
                    // 只有用户在未保存确认里点了取消才终止整批
                    _openFileQueue.Clear();
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.OpenExternalFiles", ex);
        }
        finally
        {
            _drainingOpenQueue = false;
        }
    }
}
