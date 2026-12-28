namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> CaptureIndexStrings() =>
        new Dictionary<string, (string Zh, string En)>
        {
            ["Quick.Inbox"] = ("速记收件箱", "Quick inbox"),
            ["Quick.ScopeName"] = ("速记", "Quick note"),
            ["Quick.Scope"] = ("速记", "Quick"),
            ["Quick.Untitled"] = ("未命名速记", "Untitled quick note"),
            ["Quick.Index"] = ("正在检索笔记正文…", "Searching notes…"),
            ["Quick.NoMatch"] = ("速记中没有匹配项", "No quick notes matched"),
            ["Quick.Truncated"] = ("笔记索引未完整加载，部分结果可能缺失", "Note index incomplete. Some results may be missing."),
            ["Quick.Checked"] = ("已查 {0} 篇速记、{2} 篇本地笔记和 {1} 个最近文件名。", "Checked {0} quick notes, {2} local notes and {1} recent filenames."),
            ["Quick.None"] = ("未找到匹配的笔记", "No matching notes"),
            ["Quick.Count"] = ("本地速记共检索 {0} 篇", "Searched {0} local quick notes"),
            ["Quick.Open"] = ("打开收件箱", "Open inbox"),
            ["Quick.Generated"] = ("本地笔记", "Local note"),
            ["Quick.All"] = ("查看全部速记", "All quick notes"),
            ["Quick.New"] = ("Enter 将新建笔记", "Enter creates a note"),
        };
}
