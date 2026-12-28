using System.IO;
using System.Text.RegularExpressions;
using TodoApp.Models;

namespace TodoApp.Services;

internal sealed class ChecklistRow
{
    public required NoteLink Source { get; init; }
    public required string Raw { get; init; }
    public required TodoQuickParseResult Plan { get; init; }
    public bool CheckedInNote { get; init; }
    public bool Linked { get; init; }
    public bool Repeated { get; init; }
    public bool CanChoose => !Linked && !CheckedInNote;
    public bool Selected { get; set; }
    public string Title => string.IsNullOrWhiteSpace(Plan.Title) ? Raw : Plan.Title;
    public string Location => Loc.F("P.ExtractRow", Source.Line + 1) +
        (string.IsNullOrEmpty(Source.Section) ? "" : " · " + Source.Section);
    public string Status => CheckedInNote ? Loc.Get("P.ExtractDone") : Linked ? Loc.Get("P.ExtractLinked")
        : Repeated ? Loc.Get("P.ExtractRepeat") : "";
    public string DateLabel => Plan.DueAt is DateTime d
        ? (Plan.ReminderEnabled ? Loc.F("P.ExtractDeadline", d.ToString("g")) : d.ToString("g"))
        : Loc.Get("P.ExtractNew");
}

internal static partial class NoteChecklist
{
    internal const int MaxRows = 500;

    [GeneratedRegex(@"^(?:[-+*]|\d{1,9}[.)])\s+\[([ xX])\]\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Checkbox();

    internal static IEnumerable<(int Index, string Input, string Text, string? Heading)> SourceLines(string text, CancellationToken token = default)
    {
        using var reader = new StringReader(text);
        int fence = 0;
        char marker = default;

        for (int line = 0; reader.ReadLine() is { } input; line++)
        {
            token.ThrowIfCancellationRequested();
            var row = input.Trim();
            while (row.StartsWith('>')) row = row[1..].TrimStart();
            if (row.Length == 0) continue;
            if (row[0] is '\u0060' or '~')
            {
                int count = 1;
                while (count < row.Length && row[count] == row[0]) count++;
                if (fence == 0 && count >= 3) { marker = row[0]; fence = count; }
                else if (fence > 0 && row[0] == marker && count >= fence && row.Length == count) fence = 0;
                continue;
            }
            if (fence != 0) continue;
            if (row[0] == '#')
            {
                int hashes = 1;
                while (hashes < row.Length && row[hashes] == '#') hashes++;
                if (hashes <= 6 && hashes < row.Length && char.IsWhiteSpace(row[hashes]))
                {
                    var title = row[hashes..].Trim();
                    yield return (line, input, row, title[..Math.Min(120, title.Length)]);
                }
                continue;
            }
            yield return (line, input, row, null);
        }
    }

    internal static List<ChecklistRow> Extract(string path, string text, int first, int last,
        IReadOnlyList<NoteLink> links, DateTime now, CancellationToken token = default)
    {
        var all = new List<(NoteLink Link, string Text, bool Done)>();
        var duplicates = new Dictionary<string, int>(StringComparer.Ordinal);
        var bySection = new Dictionary<(string Text, string Heading), int>();
        string section = "";
        foreach (var (line, input, row, heading) in SourceLines(text, token))
        {
            if (heading != null) { section = heading; continue; }
            var match = Checkbox().Match(row);
            if (!match.Success) continue;
            var raw = match.Groups[2].Value.Trim();
            if (raw.Length == 0) continue;
            var source = NoteLink.Create(path, line, input) with { Section = section };
            duplicates[source.Quote] = duplicates.GetValueOrDefault(source.Quote) + 1;
            var position = (source.Quote, section);
            bySection[position] = bySection.GetValueOrDefault(position) + 1;
            if (line < first || line > last) continue;
            all.Add((source, raw, match.Groups[1].Value != " "));
            if (all.Count > MaxRows) throw new InvalidDataException(Loc.F("P.ExtractLimit", MaxRows));
        }
        var rows = new List<ChecklistRow>(all.Count);
        var byQuote = links.Where(l => string.Equals(l.FilePath, path, StringComparison.OrdinalIgnoreCase))
            .ToLookup(l => l.Quote, StringComparer.Ordinal);
        foreach (var (link, raw, done) in all)
        {
            token.ThrowIfCancellationRequested();
            bool repeat = duplicates[link.Quote] > 1;
            bool sameSectionUnique = bySection[(link.Quote, link.Section ?? "")] == 1;
            bool linked = byQuote[link.Quote].Any(l => l.Matches(link) &&
                (l.Line == link.Line || !repeat || sameSectionUnique && !string.IsNullOrEmpty(l.Section) && l.Section == link.Section));
            rows.Add(new ChecklistRow
            {
                Source = link,
                Raw = raw,
                Plan = EntryPlan.Parse(raw, now, now.Date, EntryChoice.Auto),
                CheckedInNote = done,
                Linked = linked,
                Repeated = repeat && !linked && !done,
                Selected = !done && !linked && !repeat
            });
        }
        return rows;
    }
}
