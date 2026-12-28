namespace TodoApp.Services;

internal sealed record DiskBreakdown(GrowthLine[] Rows, long Size, long Added, long Removed, GrowthLine? Largest)
{
    internal static DiskBreakdown Filter(GrowthLine[] source, string query, int scope, int order, CancellationToken token)
    {
        var matcher = new FileMatcher(query);
        var selection = new List<GrowthLine>();
        GrowthLine? top = null;
        long size = 0, growth = 0, reduction = 0, highest = -1;
        foreach (var row in source)
        {
            token.ThrowIfCancellationRequested();
            if (scope == 1 && row.Delta <= 0 || scope == 2 && row.Delta >= 0 || scope == 3 && row.Delta == 0 ||
                query.Length > 0 && !matcher.Matches(row.Name)) continue;
            selection.Add(row);
            size = checked(size + row.Bytes);
            if (row.Delta > 0) growth = checked(growth + row.Delta);
            if (row.Delta < 0) reduction = checked(reduction - row.Delta);
            long rank = row.Prior == null ? row.Bytes : Math.Abs(row.Delta);
            if (rank > highest) { top = row; highest = rank; }
        }
        token.ThrowIfCancellationRequested();
        var rows = order switch
        {
            1 => selection.OrderByDescending(r => r.Bytes).ToArray(),
            2 => selection.OrderByDescending(r => Math.Abs(r.Delta)).ToArray(),
            _ => selection.ToArray()
        };
        token.ThrowIfCancellationRequested();
        return new(rows, size, growth, reduction, top);
    }
}
