namespace TodoApp.Models;

/// <summary>The original line is a hint. A nearby matching quote survives inserted lines.</summary>
public sealed record NoteLink(string FilePath, int Line, string Quote)
{
    internal static NoteLink Create(string path, int line, string selection)
    {
        string quote = selection.Trim().Split(['\n', '\r'], 2)[0].Trim();
        return new(path, Math.Max(0, line), quote[..Math.Min(240, quote.Length)]);
    }

    internal int Locate(string text)
    {
        int best = -1, line = 0;
        long distance = long.MaxValue;
        foreach (var source in text.AsSpan().EnumerateLines())
        {
            if (!string.IsNullOrWhiteSpace(Quote) && source.Contains(Quote, StringComparison.Ordinal))
            {
                long delta = Math.Abs((long)line - Line);
                if (delta < distance) { best = line; distance = delta; }
            }
            line++;
        }
        return best >= 0 ? best : Math.Clamp(Line, 0, Math.Max(0, line - 1));
    }

    internal bool Matches(NoteLink other) =>
        string.Equals(FilePath, other.FilePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Quote, other.Quote, StringComparison.Ordinal);
}
