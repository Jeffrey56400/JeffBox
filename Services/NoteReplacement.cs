using System.IO;
using System.Text;

namespace TodoApp.Services;

internal sealed record NoteReplacement(string Original, string Needle, string Value, StringComparison Comparison,
    int First, int Last, int Count, string Examples)
{
    internal static NoteReplacement Inspect(string original, int start, int length, string needle,
        string replace, bool matchCase, CancellationToken token = default)
    {
        if (start < 0 || length < 0 || start > original.Length - length)
            throw new ArgumentOutOfRangeException(nameof(start));
        if (needle.Length == 0) throw new InvalidDataException(Loc.Get("Md.FindInDocName"));
        int count = 0, first = -1, last = -1, line = 1, scanned = 0;
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var snippets = new StringBuilder();
        int end = start + length;
        for (int i = start; i <= end - needle.Length;)
        {
            token.ThrowIfCancellationRequested();
            int hit = original.IndexOf(needle, i, end - i, comparison);
            if (hit < 0) break;
            i = hit + needle.Length;
            if (original.AsSpan(hit, needle.Length).SequenceEqual(replace.AsSpan())) continue;
            if (first < 0) first = hit;
            last = hit;
            count++;
            if (count > 8) continue;
            for (int at = scanned; at < hit; at++)
                if (original[at] == '\n' || original[at] == '\r' && (at + 1 == original.Length || original[at + 1] != '\n')) line++;
            scanned = hit;
            int left = Math.Max(0, hit - 22), right = Math.Min(original.Length, i + 24);
            var previous = original.AsSpan(left, hit - left).LastIndexOfAny('\r', '\n');
            var next = original.AsSpan(i, right - i).IndexOfAny('\r', '\n');
            if (previous >= 0) left += previous + 1;
            if (next >= 0) right = i + next;
            if (left > 0 && char.IsLowSurrogate(original[left])) left--;
            if (right < original.Length && right > 0 && char.IsHighSurrogate(original[right - 1])) right++;
            string head = (left > 0 && original[left - 1] is not ('\r' or '\n') ? "…" : "") + original[left..hit];
            string tail = original[i..right] + (right < original.Length && original[right] is not ('\r' or '\n') ? "…" : "");
            if (count > 1) snippets.AppendLine();
            snippets.Append("L").Append(line).Append("   ").Append(head).Append("⟦").Append(original, hit, needle.Length)
                .Append("⟧").AppendLine(tail);
            snippets.Append("   →   ").Append(head).Append("⟦").Append(replace).Append("⟧").AppendLine(tail);
        }
        return new(original, needle, replace, comparison, first, last, count, snippets.ToString());
    }

    internal (int Start, int Length, string Text) Edit(bool all)
    {
        if (Count == 0 || First < 0) throw new InvalidOperationException("No replacement matches.");
        int length = (all ? Last - First : 0) + Needle.Length;
        long size = (long)Original.Length + (long)(Value.Length - Needle.Length) * (all ? Count : 1);
        if (size > Math.Max(Original.Length, 2 * 1024 * 1024))
            throw new InvalidDataException(ToolFiles.T("替换后文档过大，请缩小选区。", "The result is too large. Limit the selection."));
        return (First, length, all ? Original.Substring(First, length).Replace(Needle, Value, Comparison) : Value);
    }
}
