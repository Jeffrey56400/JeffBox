using System.IO;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    /// <summary>消费"打开方式"请求：切到笔记工具并加载该文件</summary>
    public async void ConsumeOpenRequest()
    {
        try
        {
            var reqPath = Path.Combine(AppPaths.DataDir, "open_request.txt");
            if (!System.IO.File.Exists(reqPath)) return;
            var mdPath = System.IO.File.ReadAllText(reqPath).Trim();
            System.IO.File.Delete(reqPath);
            if (mdPath.Length == 0 || !System.IO.File.Exists(mdPath)) return;
            SwitchTool(ToolTab.Md);
            await MdView.OpenExternalAsync(mdPath);
        }
        catch { }
    }
}
