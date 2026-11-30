using System.Diagnostics;
using System.Windows;
using TodoApp.Services;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace TodoApp;

public partial class MainWindow
{
    // ---------- 数据备份 ----------

    void BackupExportBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ZIP|*.zip",
            FileName = $"JeffBox-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Title = Loc.Get("BackupExport"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            DataBackup.Export(dlg.FileName);
            ShowTrayInfo(Loc.Get("BackupLabel"), Loc.F("BackupDoneFmt", dlg.FileName));
        }
        catch (Exception ex)
        {
            AppLog.Error("BackupExport", ex, dlg.FileName);
            _ = Views.ThemeDialog.AlertAsync(Loc.Get("BackupExport"), Loc.Get("ImportFailed") + " · " + dlg.FileName);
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

            // 覆盖前把当前数据先存一份临时安全副本，误导入还能救
            _ = DataBackup.ExportToTemp();
            DataBackup.Restore(zipPath);

            // 先释放 IPC 与单实例互斥体，再拉起新进程并传入 --wait-pid 等待本进程彻底退出
            if (System.Windows.Application.Current is App app)
                app.ReleaseSingleInstanceForRestart();
            var exe = Environment.ProcessPath ?? "";
            if (shutdownApp && !string.IsNullOrEmpty(exe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = $"--wait-pid {Environment.ProcessId}",
                    UseShellExecute = false,
                });
            }
            if (shutdownApp)
                System.Windows.Application.Current.Shutdown();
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
            await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), Loc.Get("ImportFailed") + " · " + zipPath);
            return false;
        }
    }
}
