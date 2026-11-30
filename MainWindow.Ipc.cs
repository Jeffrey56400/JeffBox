using System.IO;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    readonly Queue<string> _openFileQueue = new();
    bool _drainingOpenQueue;

    /// <summary>视图忙（打开 / 另存为对话框、未保存确认、拖拽）时的重试间隔：等它结束后再继续出队</summary>
    static readonly TimeSpan OpenQueueBusyRetryDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>按顺序打开单个或多个外部 Markdown 文件（连续多次 IPC/命令行触发不丢失、不并发抢弹窗）</summary>
    public void OpenExternalFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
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
                var mdPath = _openFileQueue.Peek();
                if (!File.Exists(mdPath))
                {
                    _openFileQueue.Dequeue();
                    continue;
                }
                SwitchTool(ToolTab.Md);
                var view = EnsureMdView();
                if (view.IsFileActionBusy)
                {
                    // 视图正被别的操作占用：这不是用户取消——不出队、不清队列，稍后再试，别让整批 IPC 文件被静默丢弃
                    await Task.Delay(OpenQueueBusyRetryDelay);
                    continue;
                }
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
