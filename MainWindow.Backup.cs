using System.Diagnostics;
using System.IO;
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

    internal bool TrySaveSession(bool allowProtected = false)
    {
        if (_suppressSaveOnClose) return false;
        if (_capture?.TrySaveDraft() == false) return false;
        if (_detailVm != null) CommitDetailEdits();
        FlushPendingHwSettingsSave();
        var settings = AppSettings.LastLoadFailed ? SaveResult.Protected :
            _settings.PendingSave || !File.Exists(Path.Combine(AppPaths.DataDir, "settings.json"))
                ? _settings.TrySave() : SaveResult.Unchanged;
        var draft = _mdView?.TryFlushDraft() ?? SaveResult.Unchanged;
        var todos = TodoStorage.TryFlush();
        var tools = LauncherStorage.TryFlush();
        bool Accept(SaveResult r) => r.Success || (allowProtected && r.Outcome == SaveOutcome.Protected);
        return Accept(settings) && Accept(draft) && Accept(todos) && Accept(tools);
    }

    internal bool EditingDraft => _mdView?.IsDirty == true;

    internal string SaveStatus()
    {
        if (TodoStorage.LastLoadFailed || LauncherStorage.LastLoadFailed || AppSettings.LastLoadFailed)
            return Loc.Get("Recovery.Protected");
        if (_settings.PendingSave || _hwSettingsSavePending || TodoStorage.HasPendingChanges ||
            LauncherStorage.HasPendingChanges || _mdView?.DraftPending == true)
            return Loc.Get("Recovery.Pending");
        if (_mdView?.IsDirty == true) return Loc.Get("Recovery.SavedDraft");
        var last = new[] { "todos.json", "tools.json", "settings.json", "md-drafts/draft.json" }
            .Select(f => Path.Combine(AppPaths.DataDir, f)).Where(File.Exists)
            .Select(File.GetLastWriteTime).DefaultIfEmpty().Max();
        return last == default ? Loc.Get("Recovery.NoData") :
            Loc.F("Recovery.Saved", last.ToString("yyyy-MM-dd HH:mm:ss"));
    }

    async void RecoveryBtn_Click(object sender, RoutedEventArgs e) => await ShowRecoveryAsync();

    internal async Task ShowRecoveryAsync()
    {
        try
        {
            if (!IsEnabled || Views.ThemeDialog.IsOpen) return;
            var window = new Views.RecoveryWindow(this) { Owner = this };
            if (window.ShowDialog() != true) return;
            if (window.SelectedArchive is { } zip) await ImportBackupFromPathAsync(zip);
            else if (window.SelectedDraft is { } draft)
            {
                var view = EnsureMdView();
                if (draft.Id == Guid.Empty)
                {
                    if (!view.IsDirty && !await view.RecoverPendingDraftAsync(false)) return;
                }
                else if (!await view.OpenArchivedAsync(draft)) return;
                CloseOverlaysBeforeToolSwitch();
                SwitchTool(ToolTab.Md);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Recovery.Open", ex);
            await Views.ThemeDialog.AlertAsync(Loc.Get("Recovery.Title"), Loc.Get("Recovery.Failed"));
        }
    }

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
            if (!TrySaveSession())
                throw new IOException(Loc.Get("Shell.SaveFailedMsg"));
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
        if (!ToolboxReadyToExit())
        {
            await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"),ToolFiles.T(
                "工具箱还有未保存的修改或正在执行的操作。请先处理并关闭工具箱。","Save changes or stop work and close the toolbox first."));
            return false;
        }
        // 覆盖前先把当前未失焦编辑、防抖草稿与待办/启动器刷盘（保留 5s 撤销期附件在磁盘上），
        // 打完完整安全副本 ExportToTemp() 后再开启关闭抑制并取消/提交挂起写盘与删除
        string? preimportCopy = null;
        try
        {
            if (!TrySaveSession(allowProtected: true))
            {
                await Views.ThemeDialog.AlertAsync(Loc.Get("BackupImport"), Loc.Get("Shell.SaveFailedMsg"));
                return false;
            }
            preimportCopy = DataBackup.ExportSafetyCopy(zipPath);
            CommitPendingUndo();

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

            ClearSearchCache();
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
            if (preimportCopy != null)
                ScheduleTodoSave(refreshCalendar: false);
            if (preimportCopy != null && _launchView != null)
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
