using System.Diagnostics;
using System.Windows;
using TodoApp.Services;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace TodoApp;

public partial class MainWindow
{
    // ---------- 数据备份 ----------

    /// <summary>测试注入点：替换「拉起新实例」的实现（自动化环境不能真的 spawn 进程）；正常流程为 null</summary>
    internal static Func<ProcessStartInfo, Process>? StartNewInstanceForTests;

    /// <summary>测试注入点：替换「退出本实例」的实现（自动化环境不能关掉共享的 Dispatcher）；正常流程为 null</summary>
    internal static Action? ShutdownAppForTests;

    void BackupExportBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ZIP|*.zip",
            FileName = $"JeffBox-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Title = Loc.Get("BackupExport"),
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportBackup(dlg.FileName);
    }

    /// <summary>把数据目录导出到 zipPath（选择对话框之后的全部逻辑）</summary>
    internal void ExportBackup(string zipPath)
    {
        try
        {
            // 待办与启动器都是 300ms 防抖写盘：先把最近修改落盘，否则备份里缺防抖窗口内的这一笔
            TodoStorage.Flush();
            LauncherStorage.Flush();
            DataBackup.Export(zipPath);
            ShowTrayInfo(Loc.Get("BackupLabel"), Loc.F("BackupDoneFmt", zipPath));
        }
        catch (Exception ex)
        {
            AppLog.Error("BackupExport", ex, zipPath);
            _ = Views.ThemeDialog.AlertAsync(Loc.Get("BackupExport"), Loc.Get("Shell.BackupExportFailed") + " · " + zipPath);
        }
    }

    async void BackupImportBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "ZIP|*.zip", Title = Loc.Get("BackupImport") };
        if (dlg.ShowDialog(this) != true) return;
        await ImportBackupFromPathAsync(dlg.FileName);
    }

    internal async Task<bool> ImportBackupFromPathAsync(string zipPath, bool skipConfirm = false, bool shutdownApp = true)
    {
        var check = DataBackup.ValidateBackup(zipPath);
        if (!check.IsValid)
        {
            var detail = check.InvalidEntry != null
                ? $"{Loc.Get("Shell.BackupInvalidJson")}\n({check.InvalidEntry})"
                : Loc.Get("BackupInvalid");
            await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), detail);
            return false;
        }
        if (!skipConfirm && !await Views.ThemeDialog.ConfirmAsync(Loc.Get("BackupImportConfirm"),
                Loc.Get("BackupImport"), danger: true))
            return false;
        // 覆盖前把当前数据先存一份临时安全副本，误导入还能救；路径带回失败提示，强杀/回滚不完整时有迹可循
        string? preimportCopy = null;
        try
        {
            // 抑制关闭流程里的旧数据落盘，避免覆盖刚恢复的备份文件
            _suppressSaveOnClose = true;
            _forceExit = true;
            _mdCloseConfirmed = true; // 导入是全量覆盖，不再问未保存
            _mdView?.LeaveDraftOnDiskAtClose();
            _shutdown.PrepareForBackupRestart();
            CancelTodoPendingSave();
            LauncherStorage.CancelPendingSave();

            preimportCopy = DataBackup.ExportToTemp();
            DataBackup.Restore(zipPath);

            // 先释放 IPC 与单实例互斥体，再拉起新进程并传入 --wait-pid 等待本进程彻底退出
            if (System.Windows.Application.Current is App app)
                app.ReleaseSingleInstanceForRestart();
            var exe = Environment.ProcessPath ?? "";
            var restartFailed = false;
            if (shutdownApp && !string.IsNullOrEmpty(exe))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = $"--wait-pid {Environment.ProcessId}",
                    UseShellExecute = false,
                };
                try
                {
                    if (StartNewInstanceForTests is { } startForTests) startForTests(psi);
                    else Process.Start(psi);
                }
                catch (Exception startEx)
                {
                    // 数据已恢复为备份，但新实例没拉起来：不能带着恢复前的内存数据继续运行
                    // （之后的任何编辑都会把旧数据写回、覆盖刚恢复的文件），提示用户手动重开后照常退出
                    restartFailed = true;
                    AppLog.Error("BackupImport", startEx, $"Failed to start new instance: {exe}");
                }
            }
            if (restartFailed)
                await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), Loc.Get("Shell.BackupRestoredRestartFailed"));
            if (shutdownApp)
            {
                if (ShutdownAppForTests is { } shutdownForTests) shutdownForTests();
                else System.Windows.Application.Current.Shutdown();
            }
            return true;
        }
        catch (Exception ex)
        {
            _suppressSaveOnClose = false;
            _forceExit = false;
            _mdCloseConfirmed = false;
            _shutdown.ResetAfterBackupFailure();
            // 视图侧的恢复抑制同样要撤销：否则本会话待办保存静默失效、关窗草稿处理被永久跳过
            ResetRestoreSuppression();
            _mdView?.ResetLeaveDraftOnDisk();
            // 导入前取消的待办防抖写盘补回来，磁盘重新跟上内存（否则直接关窗会丢掉导入前的最后一次修改）
            ScheduleTodoSave(refreshCalendar: false);
            AppLog.Error("BackupImport", ex, zipPath);
            var detail = Loc.Get("ImportFailed") + " · " + zipPath;
            if (!string.IsNullOrEmpty(preimportCopy))
                detail += "\n" + Loc.F("Shell.BackupPreimportKeptFmt", preimportCopy);
            // 回滚不完整：把隔离目录位置与滞留清单告诉用户（原文件还在那里，不要删）
            if (ex is ImportRollbackIncompleteException incomplete)
                detail += "\n" + Loc.F("Backup.RollbackIncompleteFmt", incomplete.QuarantineRoot,
                    string.Join("\n", incomplete.Stranded.Select(s => s.Original)));
            await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), detail);
            return false;
        }
    }
}
