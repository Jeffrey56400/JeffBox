namespace TodoApp.Services;

internal sealed class ShortcutTargetComparer : IEqualityComparer<LaunchItem>
{
    public bool Equals(LaunchItem? x, LaunchItem? y) => ReferenceEquals(x, y) ||
        x != null && y != null && LaunchCatalog.SameTarget(x, y.Path, y.Arguments, y.WorkingDir);

    public int GetHashCode(LaunchItem item) => HashCode.Combine(
        LaunchCatalog.TargetHash(item.Path),
        StringComparer.Ordinal.GetHashCode(item.Arguments.Trim()),
        StringComparer.OrdinalIgnoreCase.GetHashCode(item.WorkingDir.Trim().TrimEnd('\\', '/')));
}

internal sealed class ShortcutOrganizer(LauncherData initial)
{
    internal LauncherData Data { get; private set; } = LauncherStorage.CloneData(initial);
    LauncherData? _previous;
    int _changes;
    internal bool Dirty => _changes != 0;
    internal bool CanUndo => _previous != null;

    internal bool Undo()
    {
        if (_previous == null) return false;
        Data = _previous;
        _previous = null;
        _changes--;
        return true;
    }

    void Record()
    {
        _previous = LauncherStorage.CloneData(Data);
        _changes++;
    }

    internal HashSet<LaunchItem> Duplicates() => LaunchCatalog.All(Data).Select(p => p.Item)
        .GroupBy(i => i, new ShortcutTargetComparer()).Where(g => g.Skip(1).Any()).SelectMany(g => g).ToHashSet();

    LaunchItem[] Resolve(IEnumerable<LaunchItem> requested)
    {
        var selection = requested.ToHashSet();
        var items = LaunchCatalog.All(Data).Select(p => p.Item).Where(selection.Contains).ToArray();
        if (items.Length != selection.Count) throw new InvalidOperationException(Loc.Get("P.Changed"));
        return items;
    }

    internal string Move(IReadOnlyCollection<LaunchItem> selected, LaunchCategory to)
    {
        if (!Data.Categories.Contains(to)) return Loc.Get("P.Changed");
        var existing = to.Items.ToHashSet();
        var moving = Resolve(selected).Where(t => !existing.Contains(t)).ToArray();
        if (moving.Length == 0) return Loc.Get("P.NoChanges");
        var seen = new HashSet<LaunchItem>(to.Items, new ShortcutTargetComparer());
        if (moving.Any(t => !seen.Add(t))) return Loc.Get("P.Conflict");
        Record();
        var movingSet = moving.ToHashSet();
        foreach (var cat in Data.Categories) cat.Items.RemoveAll(movingSet.Contains);
        to.Items.AddRange(moving);
        return Loc.F("P.Moved", moving.Length, string.IsNullOrWhiteSpace(to.Name) ? Loc.Get("CatDefaultName") : to.Name);
    }

    internal string Pin(IReadOnlyCollection<LaunchItem> selected, bool pin)
    {
        var changed = Resolve(selected).Where(i => i.DockPinned != pin).ToArray();
        if (changed.Length == 0) return Loc.Get("P.NoChanges");
        var order = LaunchCatalog.Pinned(Data).Select(p => p.Item).ToList();
        if (pin && order.Count + changed.Length > 8) return Loc.Get("Dock.Full");
        Record();
        foreach (var item in changed)
        {
            item.DockPinned = pin;
            item.PinOrder = 0;
            if (pin) order.Add(item); else order.Remove(item);
        }
        for (int i = 0; i < order.Count; i++) order[i].PinOrder = i + 1;
        return Loc.F("P.PinsUpdated", changed.Length);
    }

    internal string RemoveSteps(IReadOnlyCollection<LaunchItem> selected, LaunchWorkspace? plan)
    {
        if (plan == null || !Data.Workspaces.Contains(plan)) return Loc.Get("P.NoWork");
        var ids = Resolve(selected).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (LaunchCatalog.All(Data).Where(t => ids.Contains(t.Item.Id)).GroupBy(t => t.Item.Id, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != 1))
            return Loc.Get("P.Changed");
        if (!plan.Steps.Any(s => ids.Contains(s.ItemId))) return Loc.Get("P.NoWork");
        Record();
        var n = plan.Steps.RemoveAll(s => ids.Contains(s.ItemId));
        return Loc.F("P.Removed", n);
    }

    internal string Remove(IReadOnlyCollection<LaunchItem> selected)
    {
        var items = Resolve(selected).ToHashSet();
        if (items.Count == 0) return Loc.Get("P.NoChanges");
        Record();
        foreach (var group in Data.Categories) group.Items.RemoveAll(items.Contains);
        LaunchCatalog.NormalizePins(Data);
        return Loc.F("P.Deleted", items.Count);
    }

    internal void Sort(bool byCount)
    {
        if (Data.SortByCount == byCount) return;
        Record();
        Data.SortByCount = byCount;
    }
}
