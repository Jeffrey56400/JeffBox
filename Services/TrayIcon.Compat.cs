namespace TodoApp.Services;

// 过渡兼容：todo 分支把 MainWindow.Clipboard/Detail/Reminders 中的 4 处 System.Windows.Forms.ToolTipIcon 调用
// 迁移到 ShowTrayWarning/ShowTrayInfo 后，shell 会在最终里程碑移除此文件并关闭 UseWindowsForms。
static class TrayIconCompatExtensions
{
    public static void ShowBalloonTip(this TrayIcon tray, int timeoutMs, string title, string text,
        System.Windows.Forms.ToolTipIcon icon)
    {
        var mapped = icon switch
        {
            System.Windows.Forms.ToolTipIcon.Warning => TrayBalloonIcon.Warning,
            System.Windows.Forms.ToolTipIcon.Error => TrayBalloonIcon.Error,
            System.Windows.Forms.ToolTipIcon.Info => TrayBalloonIcon.Info,
            _ => TrayBalloonIcon.None,
        };
        tray.ShowBalloonTip(timeoutMs, title, text, mapped);
    }
}
