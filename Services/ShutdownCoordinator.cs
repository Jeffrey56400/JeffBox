using System.Windows;

namespace TodoApp.Services;

public enum CloseAction
{
    AllowClose,
    HideToTray,
    PromptConfirm,
    CancelInProgress,
}

public enum SessionEndingAction
{
    AllowSessionEnd,
    CancelAndPrompt,
    CancelInProgress,
}

/// <summary>
/// 主窗口关闭与会话结束状态机（无 UI 依赖，可纯单测）：
/// 统一管理强制退出、最小化到托盘、确认弹窗前显示窗口、并发关闭/SessionEnding 重入锁与窗口边界保存判定。
/// </summary>
public sealed class ShutdownCoordinator
{
    public bool ForceExit { get; set; }
    public bool MdCloseConfirmed { get; set; }
    public bool IsConfirming { get; private set; }
    public bool IsClosingCommitted { get; private set; }

    public CloseAction BeginClosing(
        bool minimizeToTray,
        bool hasDirtyMd,
        bool isWindowVisibleAndNotMinimized,
        out bool shouldShowWindowBeforePrompt)
    {
        shouldShowWindowBeforePrompt = false;

        if (IsConfirming)
            return CloseAction.CancelInProgress;

        if (!ForceExit && minimizeToTray)
            return CloseAction.HideToTray;

        if (hasDirtyMd && !MdCloseConfirmed)
        {
            IsConfirming = true;
            shouldShowWindowBeforePrompt = !isWindowVisibleAndNotMinimized;
            return CloseAction.PromptConfirm;
        }

        IsClosingCommitted = true;
        return CloseAction.AllowClose;
    }

    public void CompleteConfirmation(bool confirmed)
    {
        IsConfirming = false;
        if (confirmed)
        {
            MdCloseConfirmed = true;
            IsClosingCommitted = true;
        }
        else
        {
            ForceExit = false;
            MdCloseConfirmed = false;
            IsClosingCommitted = false;
        }
    }

    public SessionEndingAction BeginSessionEnding(bool hasDirtyMd)
    {
        if (IsConfirming)
            return SessionEndingAction.CancelInProgress;

        if (hasDirtyMd && !MdCloseConfirmed)
        {
            ForceExit = true;
            return SessionEndingAction.CancelAndPrompt;
        }

        ForceExit = true;
        IsClosingCommitted = true;
        return SessionEndingAction.AllowSessionEnd;
    }

    public void PrepareForBackupRestart()
    {
        ForceExit = true;
        MdCloseConfirmed = true;
        IsConfirming = false;
        IsClosingCommitted = true;
    }

    public void ResetAfterBackupFailure()
    {
        ForceExit = false;
        MdCloseConfirmed = false;
        IsConfirming = false;
        IsClosingCommitted = false;
    }

    /// <summary>最小化窗口（含 Win32 -32000 哨兵坐标）与无效矩形绝不覆盖窗口位置记忆</summary>
    public static bool ShouldSaveWindowBounds(WindowState state, Rect bounds)
    {
        if (state == WindowState.Minimized) return false;
        if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
            return false;
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        if (bounds.X <= -30000 && bounds.Y <= -30000) return false;
        return true;
    }
}
