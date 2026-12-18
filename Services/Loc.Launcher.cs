namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> LauncherStrings() =>
    [
        new("Launcher.SearchPlaceholder", ("搜索名称 / 拼音首字母 / 路径（直接打字，Esc 清空）", "Search name, pinyin initials, or path (type to search, Esc to clear)")),
        new("Launcher.SearchEmpty", ("没有匹配的快捷方式", "No matching shortcuts")),
        new("Launcher.SearchScope", ("跨分类 · {0} 项", "All categories · {0}")),
        new("Launcher.IconReset", ("恢复默认图标", "Reset icon")),
        new("Launcher.TargetLabel", ("目标", "Target")),
        new("Launcher.TargetPlaceholder", ("路径、https:// 网址、ms-settings: 协议或命令（如 notepad）", "Path, https:// URL, ms-settings: protocol or command (e.g. notepad)")),
        new("Launcher.ArgsLabel", ("参数", "Args")),
        new("Launcher.ArgsPlaceholder", ("启动参数（可选）", "Launch arguments (optional)")),
        new("Launcher.WorkDirLabel", ("工作目录", "Work dir")),
        new("Launcher.WorkDirPlaceholder", ("工作目录（可选）", "Working directory (optional)")),
        new("Launcher.InvalidTarget", ("目标无效或不存在：{0}", "Invalid or missing target: {0}")),
        new("Launcher.DuplicateTarget", ("该目标已在当前分类中存在：{0}", "This target already exists in this category: {0}")),
        new("Launcher.InvalidWorkDir", ("工作目录不存在：{0}", "Working directory not found: {0}")),
        new("Launcher.LaunchFailedTitle", ("启动失败", "Launch failed")),
        new("Launcher.LaunchFailedBody", ("无法启动目标：{0}", "Could not launch target: {0}")),
        new("Launcher.DataCorruptTitle", ("快捷启动数据读取失败", "Failed to read launcher data")),
        new("Launcher.DataCorruptHint", ("tools.json 已损坏，原文件已备份为 .corrupt-*，本次改动不会写盘，避免覆盖你的数据", "tools.json is corrupt; a .corrupt-* backup was kept and writing is disabled this session to protect your data")),
        new("Launcher.ReadOnlyBanner", ("tools.json 已损坏并开启只读保护（已备份为 .corrupt-*），本次改动不会写盘", "tools.json is corrupt — read-only protection active (.corrupt-* backup kept)")),
        new("Launcher.CtrlKeepTip", ("按住 Ctrl 启动可保留窗口", "Hold Ctrl while launching to keep window open")),
        new("Launcher.SearchName", ("搜索快捷方式", "Search shortcuts")),
        new("Launcher.ClearSearch", ("清空搜索", "Clear search")),
        new("Launcher.CategoriesName", ("分类列表", "Categories")),
        new("Launcher.PickFolder", ("选择文件夹", "Choose folder")),
        new("Launcher.PickWorkDir", ("选择工作目录", "Choose working directory")),
        new("Launcher.TilesName", ("快捷方式列表", "Shortcuts")),
        new("Launcher.RunAsAdmin", ("以管理员身份运行", "Run as administrator")),
        new("Launcher.OpenFileLocation", ("打开文件所在位置", "Open file location")),
        new("Launcher.OpenLocationFailedBody", ("无法打开所在位置：{0}", "Could not open file location: {0}")),
        new("Launcher.ViewGrid", ("网格", "Grid")),
        new("Launcher.ViewList", ("列表", "List")),
        new("Launcher.ViewGridTip", ("网格磁贴视图", "Grid tile view")),
        new("Launcher.ViewListTip", ("紧凑列表视图", "Compact list view")),
    ];
}
