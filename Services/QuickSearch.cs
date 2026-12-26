using TodoApp.Models;

namespace TodoApp.Services;

internal enum SearchKind { Todo, Note, Shortcut, Workspace, SmartList, Command, CreateTask, CreateNote }
internal sealed record SearchResult(SearchKind Kind, string Key, string Title, string Detail, int Line = 0)
{
    public bool Completed { get; init; }
    public bool Pinned { get; init; }
    public EntryChoice Schedule { get; init; }
    public string Label => Loc.Get(Kind switch
    {
        SearchKind.Todo => "NavTodo",
        SearchKind.Note => "NavMd",
        SearchKind.Shortcut => "NavLaunch",
        SearchKind.Workspace => "Workspace.Title",
        SearchKind.SmartList => "Lists.Title",
        _ => "Palette.Action"
    });

    public override string ToString() => $"{Label} · {Title}";

    public string Glyph => Kind switch
    {
        SearchKind.Todo => Completed ? "\uE73A" : "\uE739",
        SearchKind.Note => "\uE70B",
        SearchKind.Shortcut => "\uE8A9",
        SearchKind.Workspace => "\uE8F1",
        SearchKind.SmartList => "\uE8A4",
        SearchKind.Command when Key == "Layout.GoFocus" => "\uE80F",
        SearchKind.Command when Key == "Layout.GoSide" => "\uE700",
        SearchKind.Command when Key == "Layout.GoTabs" => "\uECA5",
        SearchKind.Command when Key == "Timeline.Go" => "\uE823",
        SearchKind.Command => "\uE713",
        _ => "\uE710"
    };
}

internal readonly record struct SearchPage(List<SearchResult> Items, bool HasMore);

internal sealed class QuickSearch
{
    readonly TodoItem[] _tasks;
    sealed record ShortcutText(LaunchItem Item, string Initials, string Leaf);
    readonly Lazy<ShortcutText[]> _apps;
    readonly LaunchWorkspace[] _workspaces;
    readonly SmartList[] _lists;
    readonly string[] _recent;
    readonly MdFolderIndex _index;

    internal QuickSearch(IEnumerable<TodoItem> roots, LauncherData launcher, IEnumerable<string> recent, MdFolderIndex index,
        IEnumerable<SmartList>? lists = null)
    {
        // Capture the search fields on the UI thread. The worker never enumerates a live WPF collection.
        _tasks = roots.SelectMany(TodoTrash.Walk).Select(t => new TodoItem
        {
            Id = t.Id, Text = t.Text, Details = t.Details, IsDone = t.IsDone, DueAt = t.DueAt,
            Priority = t.Priority, Children = t.Children.Count == 0 ? [] : [new TodoItem()]
        }).ToArray();
        var apps = launcher.Categories.SelectMany(c => c.Items).ToArray();
        _apps = new(() => apps.Select(item => new ShortcutText(item, Pinyin.GetInitials(item.Name),
            Pinyin.ExtractPathLeaf(item.Path))).ToArray());
        _workspaces = launcher.Workspaces.ToArray();
        _lists = lists?.OrderByDescending(l => l.Pinned).ToArray() ?? [];
        _recent = recent.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        _index = index;
    }

    static readonly string[] Commands = ["Recovery.Title", "Workspace.Title", "Palette.OpenFolder",
        "SettingsTitle", "Todo.ReviewDaily", "Todo.ReviewWeekly", "Activity.Title", "Focus.Mini", "Focus.Timer", "Capture.Title",
        "Layout.GoFocus", "Layout.GoSide", "Layout.GoTabs", "Timeline.Go"];

    internal static (string Scope, string Query) SplitQuery(string raw)
    {
        var query = raw.Trim();
        if (query.StartsWith('>')) return (">", query[1..].Trim());
        if (query.Length >= 2 && query[1] == ':' && "tnaw".Contains(char.ToLowerInvariant(query[0])))
            return (query[..1].ToLowerInvariant(), query[2..].Trim());
        return ("", query);
    }

    static int MatchRank(string title, string keyword)
    {
        if (keyword.Length == 0) return 0;
        return title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) switch
        {
            -1 => 0,
            0 => title.Length == keyword.Length ? 3 : 2,
            _ => 1
        };
    }

    internal static string TaskKeyword(string[] terms)
    {
        if (terms.Length == 0) return "";
        if (terms.Length == 1) return terms[0];
        static bool Filter(string t) => t.StartsWith('#') ||
            (t.StartsWith('!') && TodoQuickParse.TryParsePriorityToken(t, out _)) ||
            t.StartsWith("has:", StringComparison.OrdinalIgnoreCase);
        return string.Join(" ", terms.Where(t => !Filter(t)));
    }

    static string Snippet(string details, string keyword)
    {
        if (details.Length <= 120) return details;
        int hit = keyword.Length == 0 ? -1 : details.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
        int start = Math.Clamp(hit - 32, 0, details.Length - 120);
        if (start > 0 && char.IsLowSurrogate(details[start])) start--;
        int end = start + 120;
        if (char.IsHighSurrogate(details[end - 1])) end--;
        return (start == 0 ? "" : "…") + details[start..end] + (end == details.Length ? "" : "…");
    }

    static int Rank(SearchResult row, string keyword)
    {
        var name = row.Kind == SearchKind.Note ? System.IO.Path.GetFileName(row.Title) : row.Title;
        var rank = MatchRank(name, keyword);
        if (row.Kind == SearchKind.Note && System.IO.Path.GetFileNameWithoutExtension(name)
                .Equals(keyword, StringComparison.OrdinalIgnoreCase)) rank = 3;
        return rank * 2 - (row.Completed ? 1 : 0);
    }

    internal List<SearchResult> Query(string raw, CancellationToken ct = default) => QueryPage(raw, 0, ct).Items;

    internal SearchPage QueryPage(string raw, int additional, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (scope, query) = SplitQuery(raw);

        bool Include(string s) => scope.Length == 0 || scope == s;
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<SearchResult>();
        additional = Math.Clamp(additional, 0, int.MaxValue - 32);
        bool more = false;
        if (Include("t") && (query.Length > 0 || scope == "t"))
        {
            // Keep a bounded shortlist. A late exact hit must still be able to displace an early partial match.
            int take = 25 + additional;
            var best = new PriorityQueue<int, (int Score, int Order)>();
            var words = TaskKeyword(terms);
            int minimum = -1;
            for (int i = 0; i < _tasks.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var task = _tasks[i];
                int score = (task.IsDone ? 0 : 8) + Math.Clamp(task.Priority, 0, 3);
                if (best.Count == take && more)
                {
                    // Later ties cannot displace earlier rows. Skip expensive fuzzy matching only
                    // when the title, completion and priority already prove this candidate loses.
                    score += MatchRank(task.Text, words) * 16;
                    if (score <= minimum || !TodoQuery.MatchesTerms(task, terms)) continue;
                }
                else
                {
                    if (!TodoQuery.MatchesTerms(task, terms)) continue;
                    score += MatchRank(task.Text, words) * 16;
                }
                if (best.Count < take) best.Enqueue(i, (score, -i));
                else
                {
                    more = true;
                    best.EnqueueDequeue(i, (score, -i));
                    best.TryPeek(out _, out var floor);
                    minimum = floor.Score;
                }
            }
            while (best.TryDequeue(out int i, out _))
            {
                ct.ThrowIfCancellationRequested();
                var task = _tasks[i];
                var status = task.IsDone ? Loc.Get("FilterDone") : task.DueAt?.ToString("g") ?? "";
                var summary = Snippet(task.Details, words);
                if (task.IsDone && task.DueAt.HasValue) status += " · " + task.DueAt.Value.ToString("g");
                var detail = status.Length == 0 || summary.Length == 0 ? status + summary : status + " · " + summary;
                result.Add(new(SearchKind.Todo, task.Id.ToString(), task.Text, detail) { Completed = task.IsDone });
            }
            result.Reverse();
        }
        if (Include("n"))
        {
            var notePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in _index.SearchDocuments(query, 31 + additional, ct))
            {
                if (notePaths.Count == 30 + additional) { more = true; break; }
                if (!notePaths.Add(hit.FilePath)) continue;
                var detail = hit.MatchLength == 0 ? hit.Snippet : $"L{hit.LineNumber + 1}   {hit.Snippet}";
                result.Add(new(SearchKind.Note, hit.FilePath, hit.RelativePath, detail, hit.LineNumber));
            }
            foreach (var path in _recent)
            {
                if (notePaths.Add(path) && path.Contains(query, StringComparison.OrdinalIgnoreCase))
                    result.Add(new(SearchKind.Note, path, System.IO.Path.GetFileName(path), path));
            }
        }
        if (Include("a") && (query.Length > 0 || scope == "a"))
        {
            var matches = new List<(int Score, LaunchItem App)>();
            foreach (var row in _apps.Value)
            {
                ct.ThrowIfCancellationRequested();
                var item = row.Item;
                if (Pinyin.ScoreTerms(terms, item.Name, row.Initials, item.Path, row.Leaf, item.Arguments) is int score)
                    matches.Add((score, item));
            }
            more |= matches.Count > 20 + additional;
            foreach (var pair in matches.OrderByDescending(x => MatchRank(x.App.Name, query))
                .ThenByDescending(x => x.Score).ThenByDescending(x => x.App.LaunchCount).Take(20 + additional))
                result.Add(new(SearchKind.Shortcut, pair.App.Id, pair.App.Name, pair.App.Path) { Pinned = pair.App.DockPinned });
        }
        if (scope is "" or ">" or "t")
        {
            foreach (var list in _lists)
            {
                if (query.Length == 0 ? !list.Pinned && scope.Length == 0 :
                    Pinyin.ScoreItem(query, list.Name, null, list.Query) == null) continue;
                result.Add(new(SearchKind.SmartList, list.Id, list.Name, list.Query) { Pinned = list.Pinned });
            }
        }
        if (Include("w"))
        {
            foreach (var workspace in _workspaces)
                if (Pinyin.ScoreItem(query, workspace.Name, null, "") != null)
                    result.Add(new(SearchKind.Workspace, workspace.Id, workspace.Name, Loc.Get("Workspace.Hint")));
        }
        if (Include(">"))
        {
            foreach (var key in Commands)
                if (Pinyin.ScoreItem(query, Loc.Get(key), null, "") != null)
                    result.Add(new(SearchKind.Command, key, Loc.Get(key), key switch
                    {
                        "Layout.GoFocus" => Loc.Get("Layout.FocusTip"),
                        "Layout.GoSide" => Loc.Get("Layout.SideTip"),
                        "Layout.GoTabs" => Loc.Get("Layout.TabsTip"),
                        "Timeline.Go" => Loc.Get("Timeline.GoTip"),
                        _ => ""
                    }));
        }
        ct.ThrowIfCancellationRequested();
        if (query.Length > 0)
        {
            // Stable sorting preserves the existing source-specific order among equal matches.
            if (scope.Length == 0 || scope is "w" or ">" or "n")
                result = result.OrderByDescending(row => Rank(row, query)).ToList();
            if (Include("t")) result.Add(new(SearchKind.CreateTask, query, Loc.Get("Palette.NewTodo"), query));
            if (Include("n")) result.Add(new(SearchKind.CreateNote, query, Loc.Get("Palette.NewNote"), query));
        }
        return new SearchPage(result, more);
    }
}
