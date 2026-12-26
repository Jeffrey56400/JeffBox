namespace TodoApp.Services;

public sealed record SmartList
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public string Query { get; init; } = "";
    public string Filter { get; init; } = "active";
    public string Sort { get; init; } = "manual";
    public bool Pinned { get; init; }

    internal TodoQueryOptions Options
    {
        get
        {
            var (status, quick) = TodoQuery.ParseTodoFilter(Filter);
            return new(status, quick, Query, TodoQuery.ParseTodoSort(Sort));
        }
    }

    internal static List<SmartList> Normalize(IEnumerable<SmartList>? rows)
    {
        var result = new List<SmartList>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows ?? [])
        {
            if (row == null || string.IsNullOrWhiteSpace(row.Name)) continue;
            var id = row.Id;
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) ids.Add(id = Guid.NewGuid().ToString("N"));
            var options = row.Options;
            result.Add(row with { Id = id, Name = row.Name.Trim(), Query = row.Query?.Trim() ?? "",
                Filter = TodoQuery.FormatTodoFilter(options.Status, options.Quick), Sort = TodoQuery.FormatTodoSort(options.Sort) });
        }
        return result;
    }
}
