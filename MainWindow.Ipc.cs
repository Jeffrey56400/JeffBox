using System.IO;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    readonly Queue<string> _openFileQueue = new();
    bool _drainingOpenQueue;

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
                var mdPath = _openFileQueue.Dequeue();
                if (!File.Exists(mdPath)) continue;
                SwitchTool(ToolTab.Md);
                if (!await EnsureMdView().OpenExternalAsync(mdPath))
                {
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
