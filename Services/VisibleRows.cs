using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace TodoApp.Services;

// Preserve the collection identity used by WPF while publishing a bulk view change once.
internal sealed class VisibleRows<T> : ObservableCollection<T> where T : class
{
    internal bool NeedsBatch(IReadOnlyList<T> rows)
    {
        if (Math.Max(Count, rows.Count) < 96) return false;
        int a = Count, b = rows.Count, common = Math.Min(a, b), i = 0;
        if (Math.Abs(a - b) >= 64) return true;
        while (i < common && ReferenceEquals(Items[i], rows[i])) i++;
        while (a > i && b > i && ReferenceEquals(Items[a - 1], rows[b - 1])) { a--; b--; }
        return Math.Max(a, b) - i >= 64;
    }

    // Clearing a filter often restores rows between a few survivors. Keep their
    // already-realized WPF containers when a bounded number of inserts will do.
    internal bool TryExpand(IReadOnlyList<T> rows)
    {
        int extra = rows.Count - Count;
        if (Count == 0 || extra <= 0 || extra > 4096 || (long)extra * Count > 2_000_000) return false;
        int found = 0;
        for (int i = 0; i < rows.Count && found < Count; i++)
            if (ReferenceEquals(rows[i], Items[found])) found++;
        if (found != Count) return false;
        for (int i = 0; i < rows.Count; i++)
            if (i >= Count || !ReferenceEquals(rows[i], Items[i])) Insert(i, rows[i]);
        return true;
    }

    internal void Replace(List<T> rows)
    {
        if (rows.Count == Count && rows.SequenceEqual(Items)) return;
        CheckReentrancy();
        bool resized = rows.Count != Count;
        Items.Clear();
        if (Items is List<T> list) list.AddRange(rows);
        else foreach (var item in rows) Items.Add(item);
        if (resized) OnPropertyChanged(new(nameof(Count)));
        OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}
