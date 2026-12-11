namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> BackupStrings() =>
    [
        new("Backup.RollbackIncompleteFmt", ("导入失败，且部分原文件未能放回原位；它们仍保留在隔离目录，请不要删除：\n{0}\n\n未能放回的文件：\n{1}", "The import failed and some original files could not be put back; they are still kept in the quarantine directory, please do not delete it:\n{0}\n\nFiles not restored:\n{1}")),
        new("Backup.ImportInterruptedMsg", ("检测到上次备份导入没有完成（进程被强制结束或回滚不完整）。\n\n数据目录：{0}\n暂存目录：{1}\n隔离目录（导入前的原文件）：{2}\n导入前的安全副本：{3}\n开始时间：{4}\n\n如果现在的数据不完整，可以用「导入恢复」重新导入上面的安全副本。\n\n确认后将删除标记文件与暂存目录；隔离目录与安全副本会保留，请勿删除。", "The last backup import did not complete (the process was killed or the rollback was incomplete).\n\nData directory: {0}\nStaging directory: {1}\nQuarantine directory (original files from before the import): {2}\nPre-import safety copy: {3}\nStarted: {4}\n\nIf your data looks incomplete now, use Import to import the safety copy above again.\n\nConfirming removes the marker file and the staging directory; the quarantine directory and the safety copy are kept.")),
        new("Backup.ImportInterruptedAction", ("知道了", "Got it")),
        new("Backup.AutoBackupHint", ("每日自动在本地保留最近 7 份数据快照（backups/auto-YYYYMMDD.zip）", "Automatically keeps up to 7 daily local snapshots (backups/auto-YYYYMMDD.zip)")),
    ];
}
