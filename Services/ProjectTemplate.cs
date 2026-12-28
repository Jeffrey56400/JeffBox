using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TodoApp.Services;

internal sealed record TemplateProject(string Id, string Name)
{
    public override string ToString() => Name;
}
internal sealed record ProjectTemplate(string Id, string Name, string Content)
{
    internal bool BuiltIn => Id.StartsWith("preset-", StringComparison.Ordinal);
    public override string ToString() => Name;
}

internal sealed class TemplateLibrary
{
    readonly LocalRecord<List<ProjectTemplate>> _data = new("templates", JournalContext.Default.ListProjectTemplate);
    static readonly string[] Defaults = ["One", "Two", "Three", "Four", "Five", "Six"];
    internal IEnumerable<ProjectTemplate> Items =>
        Defaults.Select(k => new ProjectTemplate("preset-" + k, Loc.Get("Tpl." + k), Loc.Get("Tpl.Body" + k)))
            .Concat(_data.Value);

    internal TemplateLibrary()
    {
        if (_data.Value.Any(t => t == null || !Guid.TryParseExact(t.Id, "N", out _) ||
                string.IsNullOrWhiteSpace(t.Content) || string.IsNullOrWhiteSpace(t.Name)) ||
            _data.Value.DistinctBy(t => t.Id).Count() != _data.Value.Count)
            throw new InvalidDataException(Loc.Get("Tpl.Protected"));
    }

    internal ProjectTemplate Save(ProjectTemplate? prior, string title, string content)
    {
        title = title.Trim();
        if (prior?.BuiltIn == true || prior != null && !_data.Value.Contains(prior) ||
            title.Length is 0 or > 72 || string.IsNullOrWhiteSpace(content) || content.Length > QuickCapture.MaxLength ||
            Items.Any(t => t.Id != prior?.Id && title.Equals(t.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(Loc.Get("Tpl.Invalid"));
        var next = new ProjectTemplate(prior?.Id ?? Guid.NewGuid().ToString("N"), title, content);
        _data.Save(prior == null ? [.. _data.Value, next] : _data.Value.Select(t => t.Id == prior.Id ? next : t).ToList());
        return next;
    }

    internal void Remove(ProjectTemplate pattern)
    {
        if (pattern.BuiltIn || !_data.Value.Contains(pattern)) throw new InvalidOperationException();
        _data.Save(_data.Value.Where(t => t.Id != pattern.Id).ToList());
    }
}

internal sealed partial record TemplatePlan(string Text, string Leaf, IReadOnlyList<ChecklistRow> Tasks, string? ProjectId)
{
    [GeneratedRegex(@"\{\{(date|week|weekday|project)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Variables();

    [GeneratedRegex(@"^(\s*(?:>\s*)*(?:[-+*]|\d{1,9}[.)])\s+\[)[xX](\]\s+)", RegexOptions.CultureInvariant)]
    private static partial Regex Done();

    internal static string Render(string content, DateTime date, string project)
    {
        var output = Variables().Replace(content, m => m.Groups[1].Value switch
        {
            "date" => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "week" => $"{ISOWeek.GetYear(date):0000}-W{ISOWeek.GetWeekOfYear(date):00}",
            "weekday" => WorkHours.Name(WorkHours.Index(date)),
            _ => project.ReplaceLineEndings(" ")
        });
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        foreach (var row in NoteChecklist.SourceLines(output))
            if (row.Heading == null) lines[row.Index] = Done().Replace(row.Input, "$1 $2");
        return string.Join(Environment.NewLine, lines);
    }

    internal static TemplatePlan Prepare(ProjectTemplate template, TemplateProject project, DateTime date)
    {
        if (template.Content.Length > QuickCapture.MaxLength || project.Name.Length > 200)
            throw new InvalidDataException(Loc.Get("Tpl.TooLong"));
        string body = Render(template.Content, date, project.Name);
        if (body.Length > 512_000) throw new InvalidDataException(Loc.Get("Box.Large"));
        var identity = Encoding.UTF8.GetBytes(template.Id + "|" + project.Id);
        var leaf = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-" +
                   Convert.ToHexString(SHA256.HashData(identity))[..16] + ".md";
        var rows = NoteChecklist.Extract(JournalNote.FilePath(leaf), body, 0, int.MaxValue, [], date);
        return new(body, leaf, rows.Where(r => r.Selected).ToArray(), project.Id.Length > 0 ? project.Id : null);
    }
}
