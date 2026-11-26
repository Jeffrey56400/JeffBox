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
            Services.DataBackup.Export(dlg.FileName);
            _tray?.ShowBalloonTip(2500, Loc.Get("BackupLabel"),
                Loc.F("BackupDoneFmt", dlg.FileName), System.Windows.Forms.ToolTipIcon.Info);
        }
        catch
        {
            ShowTrayWarning(Loc.Get("ImportFailed") + " · " + dlg.FileName);
        }
    }

    async void BackupImportBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "ZIP|*.zip", Title = Loc.Get("BackupImport") };
        if (dlg.ShowDialog(this) != true) return;
        if (!Services.DataBackup.LooksLikeBackup(dlg.FileName))
        {
            ShowTrayWarning(Loc.Get("BackupInvalid"));
            return;
        }
        if (!await Views.ThemeDialog.ConfirmAsync(Loc.Get("BackupImportConfirm"),
                Loc.Get("BackupImport"), danger: true))
            return;
        try
        {
            // 覆盖前把当前数据先存一份临时安全副本，误导入还能救
            var safeCopy = Services.DataBackup.ExportToTemp();
            Services.DataBackup.Restore(dlg.FileName);
            _forceExit = true;
            _mdCloseConfirmed = true; // 导入是全量覆盖，不再问未保存
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? "",
                UseShellExecute = true,
            });
            System.Windows.Application.Current.Shutdown();
        }
        catch
        {
            ShowTrayWarning(Loc.Get("ImportFailed") + " · " + dlg.FileName);
        }
    }
}
