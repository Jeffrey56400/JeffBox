namespace TodoApp.Services;

internal enum SaveOutcome { Unchanged, Saved, Protected, Failed }

internal readonly record struct SaveResult(SaveOutcome Outcome, long Revision = 0)
{
    public bool Success => Outcome is SaveOutcome.Unchanged or SaveOutcome.Saved;
    public static SaveResult Unchanged => new(SaveOutcome.Unchanged);
    public static SaveResult Protected => new(SaveOutcome.Protected);
    public static SaveResult Failed => new(SaveOutcome.Failed);
}

internal static class DataChanges
{
    static long _generation;
    internal static long Generation => Interlocked.Read(ref _generation);
    internal static event Action<string>? Committed;

    // Notifications can originate on the background writer. Subscribers only queue work.
    internal static long Record(string directory)
    {
        if (!string.Equals(directory, AppPaths.DataDir, StringComparison.OrdinalIgnoreCase)) return Generation;
        var next = Interlocked.Increment(ref _generation);
        Committed?.Invoke(directory);
        return next;
    }
}
