using System.IO;
using TodoApp.Services;

namespace TodoApp.Models;

/// <summary>The original line is a hint. A nearby matching quote survives inserted lines.</summary>
public sealed record NoteLink(string FilePath, int Line, string Quote)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Section { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ManagedFolder { get; init; }

    internal static string? FolderOf(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent == null) return null;
        if (string.Equals(Path.GetFileName(parent),"quick-notes",StringComparison.OrdinalIgnoreCase) &&
            string.Equals(parent, QuickCapture.Root,StringComparison.OrdinalIgnoreCase)) return "quick-notes";
        if (string.Equals(Path.GetFileName(parent),"notes",StringComparison.OrdinalIgnoreCase) &&
            string.Equals(parent,Path.Combine(AppPaths.DataDir,"journal","notes"),StringComparison.OrdinalIgnoreCase))
            return "journal";
        return null;
    }

    internal NoteLink InCurrentProfile()
    {
        if (ManagedFolder is not ("quick-notes" or "journal") || string.IsNullOrWhiteSpace(FilePath)) return this;
        string leaf = Path.GetFileName(FilePath);
        if (!leaf.EndsWith(".md",StringComparison.OrdinalIgnoreCase) || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return this;
        var path = ManagedFolder == "journal" ? Path.Combine(AppPaths.DataDir,"journal","notes",leaf) :
            Path.Combine(QuickCapture.Root,leaf);
        return string.Equals(path,FilePath,StringComparison.OrdinalIgnoreCase) ? this : this with { FilePath = path };
    }

    internal static NoteLink Create(string path, int line, string selection)
    {
        string quote = selection.Trim().Split(['\n', '\r'], 2)[0].Trim();
        int cut = Math.Min(240,quote.Length);
        if (cut > 0 && char.IsHighSurrogate(quote[cut-1])) cut--;
        return new(path, Math.Max(0, line), quote[..cut]) { ManagedFolder = FolderOf(path) };
    }

    internal int Locate(string text)
    {
        int best = -1, line = 0;
        long distance = long.MaxValue;
        bool inSection = false;
        foreach (var source in text.AsSpan().EnumerateLines())
        {
            var trimmed = source.TrimStart();
            if (!string.IsNullOrEmpty(Section) && trimmed.StartsWith("#"))
            {
                var heading = trimmed.TrimStart('#');
                if (!heading.IsEmpty && char.IsWhiteSpace(heading[0]))
                    inSection = heading.Trim().StartsWith(Section, StringComparison.Ordinal);
            }
            if (!string.IsNullOrWhiteSpace(Quote) && source.Contains(Quote, StringComparison.Ordinal))
            {
                long delta = Math.Abs((long)line - Line);
                if (!string.IsNullOrEmpty(Section) && !inSection) delta += int.MaxValue;
                if (delta < distance) { best = line; distance = delta; }
            }
            line++;
        }
        return best >= 0 ? best : Math.Clamp(Line, 0, Math.Max(0, line - 1));
    }

    internal bool Matches(NoteLink other) =>
        string.Equals(FilePath, other.FilePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Quote, other.Quote, StringComparison.Ordinal) &&
        (string.IsNullOrEmpty(Section) || string.IsNullOrEmpty(other.Section) || Section == other.Section);
}
