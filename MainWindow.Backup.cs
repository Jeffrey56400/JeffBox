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
            // 先刷回未失焦详情绑定、1.5s 防抖期笔记草稿、250ms 防抖硬件监控设置及 300ms 防抖待办/启动器数据，避免备份缺最新一笔
            if (_detailVm != null)
                CommitDetailEdits();
            _mdView?.FlushDraft();
            FlushPendingHwSettingsSave();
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
        // 覆盖前先把当前未失焦编辑、防抖草稿与待办/启动器刷盘（保留 5s 撤销期附件在磁盘上），
        // 打完完整安全副本 ExportToTemp() 后再开启关闭抑制并取消/提交挂起写盘与删除
        string? preimportCopy = null;
        try
        {
            if (_detailVm != null)
                CommitDetailEdits();
            _mdView?.FlushDraft();
            FlushPendingHwSettingsSave();
            TodoStorage.Flush();
            LauncherStorage.Flush();

            preimportCopy = DataBackup.ExportToTemp();

            // 安全副本已完整落盘：现在抑制后续旧数据落盘并清理挂起队列，准备全量恢复
            _suppressSaveOnClose = true;
            _forceExit = true;
            _mdCloseConfirmed = true; // 导入是全量覆盖，不再问未保存
            _mdView?.LeaveDraftOnDiskAtClose();
            _shutdown.PrepareForBackupRestart();
            TodoStorage.SuppressSaveForRestore = true;
            AppSettings.SuppressSaveForRestore = true;
            LauncherStorage.SuppressSaveForRestore = true;
            CancelTodoPendingSave();
            LauncherStorage.CancelPendingSave();

            DataBackup.Restore(zipPath);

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
                    // 数据已恢复为备份，但新实例没拉起来：弹窗等待期间必须继续持有单实例 Mutex，防止用户双击引发双实例并发
                    restartFailed = true;
                    AppLog.Error("BackupImport", startEx, $"Failed to start new instance: {exe}");
                }
            }
            if (restartFailed)
                await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), Loc.Get("Shell.BackupRestoredRestartFailed"));
            if (shutdownApp)
            {
                // 仅在新进程成功拉起并即将退出前主动释放单实例句柄（restartFailed 时保持 Mutex，交由真实退出 OnExit 释放）
                if (!restartFailed && System.Windows.Application.Current is App app)
                    app.ReleaseSingleInstanceForRestart();

                if (ShutdownAppForTests is { } shutdownForTests) shutdownForTests();
                else System.Windows.Application.Current.Shutdown();
            }
            return true;
        }
        catch (Exception ex)
        {
            TodoStorage.SuppressSaveForRestore = false;
            AppSettings.SuppressSaveForRestore = false;
            LauncherStorage.SuppressSaveForRestore = false;
            _suppressSaveOnClose = false;
            _forceExit = false;
            _mdCloseConfirmed = false;
            _shutdown.ResetAfterBackupFailure();
            ResetRestoreSuppression();
            _mdView?.ResetLeaveDraftOnDisk();
            ScheduleTodoSave(refreshCalendar: false);
            if (_launchView != null)
            {
                try { _launchView.SaveData(); }
                catch (Exception saveEx) { AppLog.Warn("BackupImport.RecoverLauncher", "Failed rescheduling launcher save", saveEx); }
            }
            AppLog.Error("BackupImport", ex, zipPath);
            var detail = Loc.Get("ImportFailed") + " · " + zipPath;
            if (!string.IsNullOrEmpty(preimportCopy))
                detail += "\n" + Loc.F("Shell.BackupPreimportKeptFmt", preimportCopy);
            if (ex is ImportRollbackIncompleteException incomplete)
                detail += "\n" + Loc.F("Backup.RollbackIncompleteFmt", incomplete.QuarantineRoot,
                    string.Join("\n", incomplete.Stranded.Select(s => s.Original)));
            await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), detail);
            return false;
        }
    }
}
