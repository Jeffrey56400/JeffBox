using System.IO;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record ProjectScene(Guid Id, string Name, string? Project, SmartList? Filter, string? File, int Line, string? Revision,
    string? Folder, string? Tool, string? Layout, DateTime Saved)
{
    public override string ToString() => Name + "   ·   " + Saved.ToString("MM/dd HH:mm");
    internal void Validate(bool openFile, bool openFolder)
    {
        if (openFolder && Folder != null)
        {
            LocalFiles.Validate(Folder);
            if (!Directory.Exists(Folder)) throw new DirectoryNotFoundException(Folder);
        }
        if (openFile && File != null)
        {
            LocalFiles.Validate(File);
            if (!System.IO.File.Exists(File) || Path.GetExtension(File).ToLowerInvariant() is not (".md" or ".markdown" or ".txt"))
                throw new InvalidDataException(Loc.Get("Box.Missing"));
        }
    }
}

internal sealed record StudioRecipe(Guid Id, string Name, string[] Steps, string RequiredFiles, string Exclude,
    string KeyFields, int Edge, int Quality, int TargetKb, string[] GroupNames)
{
    internal static readonly string[] Allowed = ["Tables", "Chart", "Images", "Guide", "Organize", "Deliver", "Peek", "Clip", "Speech", "Actions", "Growth"];
    internal void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 90 || Steps is not { Length: > 0 and <= 12 } ||
            Steps.Any(step => !Allowed.Contains(step)) || KeyFields == null || KeyFields.Length > 255 ||
            RequiredFiles == null || RequiredFiles.Length > 4000 || Exclude == null || Exclude.Length > 1200 ||
            GroupNames == null || GroupNames.Length > 4 || GroupNames.Any(v => string.IsNullOrWhiteSpace(v) || v.Length > 200) ||
            Edge is < 1 or > 20000 || Quality is < 1 or > 100 || TargetKb is < 0 or > 99000)
            throw new InvalidDataException(T("请核对方案名称、步骤和参数。", "Check workflow name, steps and options."));
        foreach (var name in RequiredFiles.Split(['\r', '\n', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Path.IsPathRooted(name) || name.Split('/', '\\').Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException(T("清单需使用相对路径。", "Use relative paths in requirements."));
        foreach (var mask in Masks())
            if (mask.IndexOfAny([':', '/', '\\']) >= 0) throw new InvalidDataException(T("排除规则请填文件名，如 *.tmp。", "Use file masks, e.g. *.tmp."));
    }
    internal string[] Masks() => Exclude.Split(['\r', '\n', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    public override string ToString() => Name + "   ·   " + string.Join(" → ", Steps.Select(s => ToolCatalog.Find(s)?.Name ?? s));
}
