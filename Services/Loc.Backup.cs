namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> BackupStrings() =>
    [
        new("Backup.RollbackIncompleteFmt", ("导入失败，且部分原文件未能放回原位；它们仍保留在隔离目录，请不要删除：\n{0}\n\n未能放回的文件：\n{1}", "The import failed and some original files could not be put back; they are still kept in the quarantine directory, please do not delete it:\n{0}\n\nFiles not restored:\n{1}")),
    ];
}
