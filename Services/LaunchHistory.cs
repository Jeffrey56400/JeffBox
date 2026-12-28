using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TodoApp.Services;

public sealed record LaunchVisit(string Kind, string Key, DateTime AtUtc);

internal sealed record LaunchPick(LaunchCategory Category, LaunchItem Item);

internal static class LaunchCatalog
{
    internal static IEnumerable<LaunchPick> All(LauncherData data) =>
        data.Categories.SelectMany(c => c.Items.Select(item => new LaunchPick(c, item)));

    // Compare only the scheme and web authority without case. User info and URI payloads are opaque.
    readonly ref struct TargetParts
    {
        readonly ReadOnlySpan<char> _folded;
        readonly ReadOnlySpan<char> _exact;

        internal TargetParts(string target)
        {
            var text = target.AsSpan().Trim();
            int colon = text.IndexOf(':');
            if (colon < 2 || !LauncherTarget.IsValidScheme(text[..colon]))
            {
                _folded = text.TrimEnd("\\/");
                _exact = default;
                return;
            }
            int split = colon + 1;
            if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                var rest = text[(split + 2)..];
                int end = rest.IndexOfAny('/', '?', '#');
                var authority = end < 0 ? rest : rest[..end];
                if (!authority.Contains('@'))
                {
                    split += 2 + authority.Length;
                    if (text[split..].SequenceEqual("/")) text = text[..split];
                }
            }
            _folded = text[..split];
            _exact = text[split..];
        }

        internal bool Same(TargetParts other) => _folded.Equals(other._folded, StringComparison.OrdinalIgnoreCase)
            && _exact.SequenceEqual(other._exact);

        internal int Hash() => HashCode.Combine(string.GetHashCode(_folded, StringComparison.OrdinalIgnoreCase),
            string.GetHashCode(_exact, StringComparison.Ordinal));
    }

    internal static int TargetHash(string target) => new TargetParts(target).Hash();

    internal static bool SameTarget(LaunchItem item, string path, string args, string workDir) =>
        (string.Equals(item.Path, path, StringComparison.Ordinal) || new TargetParts(item.Path).Same(new TargetParts(path)))
        && string.Equals(item.Arguments.Trim(), args.Trim(), StringComparison.Ordinal)
        && string.Equals(item.WorkingDir.Trim().TrimEnd('\\', '/'), workDir.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // Reproduce the former frequency order once for imported pins. Thereafter only a user action moves them.
    internal static int PinKey(LaunchItem item) => item.DockPinned && item.PinOrder > 0 ? item.PinOrder : int.MaxValue;

    internal static IEnumerable<LaunchPick> Pinned(LauncherData data) =>
        data.Categories.SelectMany(c => c.Items.Where(i => i.DockPinned).Select(i => new LaunchPick(c, i)))
            .OrderBy(p => PinKey(p.Item)).ThenByDescending(p => p.Item.LaunchCount);

    internal static void NormalizePins(LauncherData data)
    {
        int position = 1;
        foreach (var pick in Pinned(data)) pick.Item.PinOrder = position++;
    }

    static bool Precedes(LaunchItem item, LaunchItem other)
    {
        if (item.DockPinned != other.DockPinned) return item.DockPinned;
        if (item.DockPinned && PinKey(item) != PinKey(other)) return PinKey(item) < PinKey(other);
        return item.LaunchCount > other.LaunchCount;
    }

    internal static List<LaunchPick> Focus(LauncherData data)
    {
        // Stable category order breaks ties. Ranking never mutates the user's manual order.
        var picks = new List<LaunchPick>(6);
        foreach (var category in data.Categories)
        foreach (var item in category.Items)
        {
            int at = 0;
            while (at < picks.Count)
            {
                var other = picks[at].Item;
                if (Precedes(item, other)) break;
                at++;
            }
            if (at == 6) continue;
            int duplicate = picks.FindIndex(p => SameTarget(p.Item, item.Path, item.Arguments, item.WorkingDir));
            if (duplicate >= 0 && duplicate < at) continue;
            if (duplicate >= 0) picks.RemoveAt(duplicate);
            else if (picks.Count == 6) picks.RemoveAt(5);
            picks.Insert(at, new LaunchPick(category, item));
        }
        return picks;
    }
}

internal sealed record VisitRow(string Kind, string Key, string Title, string Subtitle, string Glyph,
    DateTime AtUtc, LaunchPick? Shortcut = null)
{
    public string When
    {
        get
        {
            var time = AtUtc.ToLocalTime();
            return time.ToString(time.Date == DateTime.Today ? "HH:mm" : time.Year == DateTime.Today.Year ? "MM/dd" : "yyyy/MM/dd");
        }
    }
}

internal static class LaunchHistory
{
    internal const string App = "app", Note = "note", Plan = "workspace";
    internal const int Capacity = 30;

    internal static void Normalize(AppSettings settings)
    {
        settings.ProjectPlaces = !settings.RecentLaunchesEnabled ? [] : (settings.ProjectPlaces ?? [])
            .Where(x=>x!=null && !string.IsNullOrEmpty(x.Id) && x.Line>=0)
            .DistinctBy(x=>x.Id).Take(Capacity).ToList();
        settings.LaunchVisits = (settings.LaunchVisits ?? [])
            .Where(v => v != null && v.Kind is App or Plan or Note && !string.IsNullOrWhiteSpace(v.Key)
                && v.Key.Length <= 256 && v.AtUtc != default)
            .DistinctBy(v => (v.Kind, v.Key)).Take(Capacity).ToList();
    }

    // A note is resolved only against the editor's existing recent paths. No second path list is stored.
    internal static string NoteKey(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    internal static void RecordNote(AppSettings s, string path)
    {
        if (s.RecentLaunchesEnabled) Record(s, Note, NoteKey(path));
    }

    internal static bool Record(AppSettings settings, string kind, string key)
    {
        if (!settings.RecentLaunchesEnabled || kind is not (App or Plan or Note) ||
            string.IsNullOrWhiteSpace(key) || key.Length > 256) return false;
        var visits = settings.LaunchVisits;
        visits.RemoveAll(v => v.Kind == kind && v.Key == key);
        visits.Insert(0, new LaunchVisit(kind, key, DateTime.UtcNow));
        if (visits.Count > Capacity) visits.RemoveRange(Capacity, visits.Count - Capacity);
        return true;
    }

    internal static List<VisitRow> Resolve(AppSettings s, LauncherData data)
    {
        List<VisitRow> rows = [];
        if (!s.RecentLaunchesEnabled || s.LaunchVisits.Count == 0) return rows;
        var wanted = s.LaunchVisits.Where(v => v.Kind == App).Select(v => v.Key).ToHashSet();
        var entries = data.Categories.SelectMany(c => c.Items.Where(i => wanted.Contains(i.Id))
            .Select(i => new LaunchPick(c, i))).ToLookup(p => p.Item.Id);
        var notes = s.RecentFiles.Take(10).Select(f => (Key: NoteKey(f), Path: f)).ToArray();
        foreach (var visit in s.LaunchVisits)
        {
            switch (visit.Kind)
            {
                case App:
                    var candidates = entries[visit.Key];
                    if (candidates.Count() != 1) break;
                    var pick = candidates.First();
                    var website = pick.Item.Path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                  pick.Item.Path.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
                    string category = string.IsNullOrWhiteSpace(pick.Category.Name) ? Loc.Get("CatDefaultName") : pick.Category.Name;
                    string type = Loc.Get(website ? "Layout.Website" : "Layout.App");
                    rows.Add(new(App, visit.Key, pick.Item.Name, type == category ? type : type + " · " + category,
                        website ? "\uE774" : "\uECA5", visit.AtUtc, pick));
                    break;
                case Plan:
                    var plans = data.Workspaces.Where(w => w.Id == visit.Key).Take(2).ToArray();
                    if (plans.Length == 1)
                        rows.Add(new(Plan, visit.Key, plans[0].Name, Loc.F("Layout.PlanCount", plans[0].Steps.Count), "\uE8B7", visit.AtUtc));
                    break;
                case Note:
                    var file = notes.FirstOrDefault(f => f.Key == visit.Key).Path;
                    if (file != null)
                        rows.Add(new(Note, file, Path.GetFileName(file), Loc.Get("NavMd"), "\uE70B", visit.AtUtc));
                    break;
            }
        }
        return rows;
    }
}
