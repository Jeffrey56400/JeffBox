using TodoApp.Models;

namespace TodoApp.Services;

internal enum SearchKind { Todo, Note, Shortcut, Workspace, SmartList, Command, CreateTask, CreateNote, Math, MathError }
internal sealed record SearchResult(SearchKind Kind, string Key, string Title, string Detail, int Line = 0)
{
    public bool Completed { get; init; }
    internal Guid? PersonalId {get;init;}
    internal string? PersonalTags {get;init;}
    internal TaskSchedule? Timing { get; init; }
    internal string? SnippetText { get; init; }
    public string Preview
    {
        get
        {
            if (Timing is not { } timing) return DisplayDetail;
            string dates = timing.Summary(true);
            if (Completed) dates = dates.Length == 0 ? Loc.Get("FilterDone") : Loc.Get("FilterDone") + Environment.NewLine + dates;
            if (string.IsNullOrWhiteSpace(SnippetText)) return dates;
            return dates.Length == 0 ? SnippetText : dates + Environment.NewLine + SnippetText;
        }
    }
    public bool Pinned { get; init; }
    public string? Alias { get; init; }
    public string DisplayDetail => Alias == null ? Detail : Loc.F("P.AliasMatch",Alias) + "   ·   " + Detail;
    public EntryChoice Schedule { get; init; }
    public string Label => Loc.Get(Kind switch
    {
        SearchKind.Math or SearchKind.MathError => "Calc.Title",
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
        SearchKind.Math => "\uE8EF",
        SearchKind.MathError => "\uE946",
        SearchKind.Command when Key == "Kit.Title" => "\uE90F",
        SearchKind.Command when Key.StartsWith("Kit.Tool",StringComparison.Ordinal) => ToolCatalog.Find(Key)?.Icon ?? "\uE90F",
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
    readonly ToolPreferences? _toolbox;
    readonly Lazy<List<SearchResult>> _personal;
    internal static List<SearchResult> PersonalTitles(ToolPreferences prefs)
    {
        var output=new List<SearchResult>();
        if(!prefs.PersonalSearch)return output;
        void Read(Action action)
        {
            try{action();}
            catch(Exception ex)when(ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {AppLog.Warn("PersonalSearch","Could not read local titles.",ex);}
        }
        if(!prefs.Disabled.Contains("Home"))Read(()=>{
            foreach(var item in new LocalRecord<List<LifeItem>>("inventory",JournalContext.Default.ListLifeItem).Value)
                if(item!=null&&!string.IsNullOrWhiteSpace(item.Name))
                    output.Add(new(SearchKind.Command,"Home",item.Name,Loc.Get("Kit.ToolHome")+" · "+item.Model){PersonalId=item.Id,PersonalTags=item.Model});
        });
        if(!prefs.Disabled.Contains("Cards"))Read(()=>{
            foreach(var card in new LocalRecord<List<StudyCard>>("study",JournalContext.Default.ListStudyCard).Value)
                if(card!=null&&!string.IsNullOrWhiteSpace(card.Question))
                    output.Add(new(SearchKind.Command,"Cards",card.Question,Loc.Get("Kit.ToolCards")+" · "+card.Tags){PersonalId=card.Id,PersonalTags=card.Tags});
        });
        return output;
    }
    readonly string[] _recent;
    readonly MdFolderIndex _index;
    internal MdFolderIndex? CaptureIndex { get; }
    internal MdFolderIndex? JournalIndex { get; }
    internal int RecentCount => _recent.Length;

    internal QuickSearch(IEnumerable<TodoItem> roots, LauncherData launcher, IEnumerable<string> recent, MdFolderIndex index,
        IEnumerable<SmartList>? lists = null, MdFolderIndex? captures = null, MdFolderIndex? journal = null, ToolPreferences? tools = null)
    {
        // Capture the search fields on the UI thread. The worker never enumerates a live WPF collection.
        _tasks = roots.SelectMany(TodoTrash.Walk).Select(t => new TodoItem
        {
            Id = t.Id, Text = t.Text, Details = t.Details, IsDone = t.IsDone, DueAt = t.DueAt,
            PlannedStart = t.PlannedStart, EstimatedMinutes = t.EstimatedMinutes,
            Priority = t.Priority, Children = t.Children.Count == 0 ? [] : [new TodoItem()]
        }).ToArray();
        var apps = launcher.Categories.SelectMany(c => c.Items).ToArray();
        _apps = new(() => apps.Select(item => new ShortcutText(item, Pinyin.GetInitials(item.Name),
            Pinyin.ExtractPathLeaf(item.Path))).ToArray());
        _workspaces = launcher.Workspaces.ToArray();
        _lists = lists?.OrderByDescending(l => l.Pinned).ToArray() ?? [];
        _recent = recent.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        _index = index;
        CaptureIndex = captures;
        JournalIndex = journal;
        _toolbox = tools;
        _personal=new Lazy<List<SearchResult>>(()=>tools==null?[]:PersonalTitles(tools));
    }

    static readonly string[] Commands = ["Recovery.Title", "Workspace.Title", "Palette.OpenFolder",
        "SettingsTitle", "Todo.ReviewDaily", "Todo.ReviewWeekly", "Activity.Title", "Focus.Mini", "Focus.Timer", "Capture.Title",
        "Layout.GoFocus", "Layout.GoSide", "Layout.GoTabs", "Timeline.Go", "Hours.Title", "Quick.Inbox", "Tpl.Title", "Kit.Title"];

    internal static (string Scope, string Query) SplitQuery(string raw)
    {
        var query = raw.Trim();
        if (query.StartsWith('>')) return (">", query[1..].Trim());
        if (query.StartsWith('=')) return ("=", query[1..].Trim());
        if (query.Length >= 2 && query[1] == ':' && "tnawq".Contains(char.ToLowerInvariant(query[0])))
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
        if(row.Kind==SearchKind.Command && ToolCatalog.Find(row.Key) is { } tool &&
            tool.Words.Contains(keyword,StringComparer.OrdinalIgnoreCase))rank=Math.Max(rank,2);
        if (row.Alias != null) rank = Math.Max(rank,MatchRank(row.Alias,keyword));
        if (row.Kind == SearchKind.Note && System.IO.Path.GetFileNameWithoutExtension(name)
                .Equals(keyword, StringComparison.OrdinalIgnoreCase)) rank = 3;
        return rank * 2 - (row.Completed ? 1 : 0);
    }

    internal List<SearchResult> Query(string raw, CancellationToken ct = default) => QueryPage(raw, 0, ct).Items;

    internal SearchPage QueryPage(string raw, int additional, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (scope, query) = SplitQuery(raw);
        if (scope == "=") return new([InstantMath.Calculate(query)], false);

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
                var timing = TaskSchedule.From(task);
                var status = timing.Summary();
                var summary = Snippet(task.Details, words);
                if (task.IsDone) status = status.Length > 0 ? Loc.Get("FilterDone") + " · " + status : Loc.Get("FilterDone");
                var detail = status.Length == 0 || summary.Length == 0 ? status + summary : status + " · " + summary;
                result.Add(new(SearchKind.Todo, task.Id.ToString(), task.Text, detail)
                    { Completed = task.IsDone, Timing = timing, SnippetText = summary });
            }
            result.Reverse();
        }
        if (Include("n") || scope == "q")
        {
            var notePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int take = 30 + additional;
            void AddLocal(MdFolderIndex? source, string area)
            {
                if (source == null) return;
                foreach (var hit in source.Captures(query,take + 1,ct))
                {
                    if (!notePaths.Add(hit.FilePath)) continue;
                    var stamp = new DateTime(hit.WriteTicks,DateTimeKind.Utc).ToLocalTime().ToString("MM/dd HH:mm");
                    string extra = hit.Snippet.Length > 0 && hit.Snippet != hit.Title ? " · " + hit.Snippet : "";
                    result.Add(new(SearchKind.Note,hit.FilePath,hit.Title,Loc.Get(area) + " · " + stamp + extra,hit.LineNumber));
                }
            }
            int before = result.Count;
            if (scope == "q" || query.Length > 0) AddLocal(CaptureIndex,"Quick.ScopeName");
            if (scope != "q")
            {
                if (query.Length > 0 || scope == "n") AddLocal(JournalIndex,"Quick.Generated");
                foreach (var hit in _index.SearchDocuments(query, take + 1, ct))
                {
                    if (!notePaths.Add(hit.FilePath)) continue;
                    var detail = hit.MatchLength == 0 ? hit.Snippet : $"L{hit.LineNumber + 1}   {hit.Snippet}";
                    result.Add(new(SearchKind.Note, hit.FilePath, hit.RelativePath, detail, hit.LineNumber));
                }
            }
            if (result.Count - before > take)
            {
                more = true;
                var best = result.Skip(before).OrderByDescending(r=>Rank(r,query)).Take(take).ToList();
                result.RemoveRange(before,result.Count-before);
                result.AddRange(best);
            }
            if (scope != "q")
            {
                foreach (var path in _recent)
                {
                    if (!notePaths.Add(path) || !path.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    var name = System.IO.Path.GetFileName(path);
                    bool capture = string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)),
                        "quick-notes",StringComparison.OrdinalIgnoreCase);
                    result.Add(new(SearchKind.Note, path, capture ? InboxRow.CaptureTitle(name) : name,
                        capture ? Loc.Get("Quick.ScopeName") : path));
                }
            }
        }
        if (Include("a") && (query.Length > 0 || scope == "a"))
        {
            int take = 20 + additional;
            var shortlist = new PriorityQueue<(LaunchItem App,string? Alias),(int Rank,int Score,int Count,int Order)>();
            (int Rank,int Score,int Count,int Order) floor=default;
            var apps = _apps.Value;
            for (int i=0;i<apps.Length;i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = apps[i];
                var item = row.Item;
                if (Pinyin.ScoreTerms(terms, item.Name, row.Initials, item.Path, row.Leaf, item.Arguments, item) is not int score) continue;
                var alias = item.FindAlias(query);
                int rank=alias!=null?3:MatchRank(item.Name,query);
                var order = (rank,score,item.LaunchCount,-i);
                if (shortlist.Count<take)
                {
                    shortlist.Enqueue((item,alias),order);
                    if (shortlist.Count==take)shortlist.TryPeek(out _,out floor);
                }
                else
                {
                    more=true;
                    if(rank<floor.Rank || rank==floor.Rank && (score<floor.Score ||
                        score==floor.Score && item.LaunchCount<=floor.Count))continue;
                    shortlist.EnqueueDequeue((item,alias),order);
                    shortlist.TryPeek(out _,out floor);
                }
            }
            int start=result.Count;
            while (shortlist.TryDequeue(out var pair,out _))
            {
                ct.ThrowIfCancellationRequested();
                result.Add(new(SearchKind.Shortcut, pair.App.Id, pair.App.Name, pair.App.Path)
                    { Pinned = pair.App.DockPinned, Alias = pair.Alias });
            }
            result.Reverse(start,result.Count-start);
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
        if (_toolbox?.PersonalSearch==true && scope=="" && query.Length>=2)
        {
            foreach(var r in _personal.Value.Where(r=>r.Title.Contains(query,StringComparison.OrdinalIgnoreCase) || r.PersonalTags?.Contains(query,StringComparison.OrdinalIgnoreCase)==true).Take(12+additional))
            {ct.ThrowIfCancellationRequested();result.Add(r);}
        }
        if (Include(">"))
        {
            if (_toolbox != null)
            {
                if (scope == ">" || query.Length >= 2)
                    result.AddRange(ToolCatalog.Search(query,_toolbox));
                else if(query.Length == 1 && query[0] is >= '\u4e00' and <= '\u9fff')
                    result.AddRange(ToolCatalog.Search(query,_toolbox).Where(t=>t.Title.Contains(query)).Take(4));
            }
            var technical=ToolCatalog.TechnicalTerm(query);
            foreach (var key in Commands)
                if (technical != null ? Loc.Get(key).Contains(technical,StringComparison.OrdinalIgnoreCase) :
                    Pinyin.ScoreItem(query, Loc.Get(key), null, "") != null)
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
            if (scope.Length == 0 || scope is "w" or ">" or "n" or "q")
                result = result.OrderByDescending(row => Rank(row, query)).ToList();
            if (Include("t")) result.Add(new(SearchKind.CreateTask, query, Loc.Get("Palette.NewTodo"), query));
            if (Include("n")) result.Add(new(SearchKind.CreateNote, query, Loc.Get("Palette.NewNote"), query));
        }
        return new SearchPage(result, more);
    }
}
