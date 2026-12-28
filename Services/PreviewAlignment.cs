namespace TodoApp.Services;

internal sealed record PreviewAlignment(List<PreviewAlignment.Entry> Changes, bool Limited)
{
    internal readonly record struct Entry(int? Original, int? Current, FilePreview.LineDifference Range);
    readonly record struct Line(int Offset, int Length, int Id);
    readonly record struct Link(int Left, int Right, int Parent);

    internal static PreviewAlignment Compare(string original, string current, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var changes = new List<Entry>();
        if (original == current) return new(changes, false);

        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        Line[] Lines(string text)
        {
            var rows = new List<Line>();
            for (int i = 0; i <= text.Length;)
            {
                if ((rows.Count & 255) == 0) token.ThrowIfCancellationRequested();
                var next = text.AsSpan(i).IndexOfAny('\r', '\n');
                int end = next < 0 ? text.Length : i + next;
                var value = text[i..end];
                if (!ids.TryGetValue(value, out var id)) ids[value] = id = ids.Count;
                rows.Add(new(i, end - i, id));
                i = end + 1 < text.Length && text[end] == '\r' && text[end + 1] == '\n' ? end + 2 : end + 1;
            }
            return rows.ToArray();
        }

        var a = Lines(original);
        var b = Lines(current);
        int i = 0, j = 0, endA = a.Length, endB = b.Length;
        while (i < endA && j < endB && a[i].Id == b[j].Id) { i++; j++; }
        while (i < endA && j < endB && a[endA - 1].Id == b[endB - 1].Id) { endA--; endB--; }

        // Adjacent deletions and insertions form replacement pairs. Keep independent
        // line numbers and selection offsets for CRLF, LF, empty and missing lines.
        void Emit(int left, int right)
        {
            while (i < left || j < right)
            {
                bool before = i < left, after = j < right;
                int from = i < a.Length ? a[i].Offset : original.Length;
                int to = j < b.Length ? b[j].Offset : current.Length;
                if (!before || !after || a[i].Id != b[j].Id)
                    changes.Add(new(before ? i + 1 : null, after ? j + 1 : null,
                        new((after ? j : i) + 1, from, before ? a[i].Length : 0, to, after ? b[j].Length : 0)));
                if (before) i++;
                if (after) j++;
            }
        }
        if (i == endA || j == endB) { Emit(endA, endB); return new(changes, false); }

        // Hunt-Szymanski LCS. Only equal lines need links; no rows x columns array.
        var positions = new Dictionary<int, List<int>>();
        for (int n = j; n < endB; n++)
        {
            if (!positions.TryGetValue(b[n].Id, out var list)) positions[b[n].Id] = list = [];
            list.Add(n);
        }
        const int pairBudget = 150_000;
        long pairs = 0;
        for (int n = i; n < endA; n++)
            if (positions.TryGetValue(a[n].Id, out var list)) pairs += list.Count;
        if (pairs <= pairBudget)
        {
            var links = new List<Link>((int)pairs);
            var tails = new List<int>();
            for (int n = i; n < endA; n++)
            {
                token.ThrowIfCancellationRequested();
                if (!positions.TryGetValue(a[n].Id, out var matches)) continue;
                for (int m = matches.Count - 1; m >= 0; m--)
                {
                    int col = matches[m], lo = 0, hi = tails.Count;
                    while (lo < hi)
                    {
                        int mid = (lo + hi) / 2;
                        if (links[tails[mid]].Right < col) lo = mid + 1;
                        else hi = mid;
                    }
                    if (lo < tails.Count && links[tails[lo]].Right == col) continue;
                    links.Add(new(n, col, lo == 0 ? -1 : tails[lo - 1]));
                    if (lo == tails.Count) tails.Add(links.Count - 1);
                    else tails[lo] = links.Count - 1;
                }
            }
            if (tails.Count != 0)
            {
                int cursor = tails[^1];
                for (int n = tails.Count - 1; n >= 0; n--)
                {
                    tails[n] = cursor;
                    cursor = links[cursor].Parent;
                }
                foreach (var p in tails)
                {
                    var match = links[p];
                    Emit(match.Left, match.Right);
                    i++; j++;
                }
            }
        }
        else
        {
            // Very repetitive text can have hundreds of millions of matching pairs.
            // Keep a bounded lookahead and disclose the approximation in the UI.
            while (i < endA && j < endB)
            {
                token.ThrowIfCancellationRequested();
                if (a[i].Id == b[j].Id) { i++; j++; continue; }
                int left = i + 1, right = j + 1;
                for (int span = 1; span <= 48; span++)
                {
                    if (j + span < endB && a[i].Id == b[j + span].Id) { left = i; right = j + span; break; }
                    if (i + span < endA && a[i + span].Id == b[j].Id) { left = i + span; right = j; break; }
                    if (i + span < endA && j + span < endB && a[i + span].Id == b[j + span].Id) break;
                }
                Emit(left, right);
            }
        }
        Emit(endA, endB);
        return new(changes, pairs > pairBudget);
    }
}
