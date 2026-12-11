using System.IO;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    readonly Queue<string> _openFileQueue = new();
    bool _drainingOpenQueue;

    /// <summary>视图忙（打开 / 另存为对话框、未保存确认、拖拽）时的重试间隔：等它结束后再继续出队</summary>
    static readonly TimeSpan OpenQueueBusyRetryDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>按顺序打开单个或多个外部 Markdown 文件（不在 UI 线程同步调用 File.Exists，避免离线 UNC 路径阻塞主界面）</summary>
    public void OpenExternalFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p))
                _openFileQueue.Enqueue(p);
        }
        if (!_drainingOpenQueue && _openFileQueue.Count > 0)
            _ = DrainOpenQueueAsync();
    }

    async Task DrainOpenQueueAsync()
    {
        _drainingOpenQueue = true;
        try
        {
            while (_openFileQueue.Count > 0 && !_shutdown.IsClosingCommitted)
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
                if (_shutdown.IsClosingCommitted) break;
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
