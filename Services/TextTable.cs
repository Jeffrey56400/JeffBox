using System.IO;
using System.Text;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record TableChange(string State, string Key, string Fields, string Old, string New, int LeftRow, int RightRow)
{
    internal CellDelta[] Cells {get;init;}=[];
    internal string? DuplicateDetail {get;init;}
    internal bool Includes(string[] terms, string? field, string? state)
    {
        if (state == "diff" ? State == "same" : state != null && State != state) return false;
        if (field != null && !Cells.Any(c => c.Field == field)) return false;
        const StringComparison ci = StringComparison.OrdinalIgnoreCase;
        foreach (string term in terms)
            if (!Key.Contains(term,ci) && !Fields.Contains(term,ci) && !Old.Contains(term,ci) && !New.Contains(term,ci) &&
                DuplicateDetail?.Contains(term,ci) != true) return false;
        return true;
    }
    internal string Inspect()
    {
        if(DuplicateDetail!=null)return ToString()+Environment.NewLine+DuplicateDetail;
        if(Cells.Length==0)return ToString();
        return Key+$"   ({LeftRow} / {RightRow})"+Environment.NewLine+string.Join(Environment.NewLine,Cells.Select(v=>v.Detail));
    }
    public string Tag => State switch
    {
        "new" => T("新增", "Added"),
        "gone" => T("缺失", "Missing"),
        "changed" => T("修改", "Changed"),
        "same" => T("未变", "Unchanged"),
        "empty" => T("空键", "Blank key"),
        _ => T("重复", "Duplicate")
    };
    public override string ToString()
    {
        return $"{Tag}    {Key}    {Fields}    {Old}  →  {New}    ({(LeftRow > 0 ? LeftRow : "–")} / {(RightRow > 0 ? RightRow : "–")})";
    }
}

internal sealed record CellDelta(string Field,string? Before,string? After)
{
    static string Show(string? value)=>value==null?T("缺列","Missing column"):value==""?T("空值","Empty"):value;
    internal decimal? Delta
    {
        get
        {
            bool Number(string? raw,out decimal amount)=>decimal.TryParse(raw,
                System.Globalization.NumberStyles.AllowDecimalPoint|System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,out amount);
            if(!Number(Before,out var x)||!Number(After,out var y))return null;
            try{return y-x;}catch(OverflowException){return null;}
        }
    }
    internal string Detail=>Field+"   "+Show(Before)+"  →  "+Show(After)+(Delta is decimal delta?"    Δ "+(delta>0?"+":"")+delta:"");
}

internal sealed record TextTable(string[] Headers, List<string[]> Rows)
{
    internal const int MaxCells = 1_000_000;
    internal const int MaxChars = 20 * 1024 * 1024;
    internal static readonly string TableFilter = "Excel / CSV / TSV|*.xlsx;*.csv;*.tsv;*.txt|All files|*.*";
    internal static TextTable FromFile(string path, CancellationToken token)
    {
        path = LocalPath(path);
        if (new FileInfo(path).Length > MaxChars) throw Invalid();
        if (Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return XlsxImport.Load(path, token);
        var content = MdFileIo.ReadSmart(path).Text;
        return Parse(content, token);
    }

    internal static InvalidDataException Invalid() => new(T(
        "请检查表头、引号和列数。文件上限 20 MiB、256 列、100 万单元格。",
        "Check headers, quoting and field counts. Limits: 20 MiB, 256 columns and 1 million cells."));

    static char Guess(ReadOnlySpan<char> text)
    {
        int tabs = 0, comma = 0, semi = 0;
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted)
            {
                if (c is '\n' or '\r') break;
                if (c == '\t') tabs++;
                if (c == ',') comma++;
                if (c == ';') semi++;
            }
        }
        return tabs > 0 ? '\t' : semi > comma ? ';' : ',';
    }

    internal static TextTable Parse(string input, CancellationToken token = default, char? separator = null)
    {
        if (input.Length > MaxChars) throw Invalid();
        var lines = new List<string[]>();
        int at = input.Length > 0 && input[0] == '\uFEFF' ? 1 : 0;
        while (at < input.Length && input[at] is '\n' or '\r') at++;
        var sep = separator ?? Guess(input.AsSpan(at));
        int cells = 0;
        var row = new List<string>();
        while (at < input.Length)
        {
            token.ThrowIfCancellationRequested();
            row.Clear();
            if (input[at] is '\r' or '\n') { at++; continue; }
            while (true)
            {
                if (++cells > MaxCells || row.Count >= 256) throw Invalid();
                string field;
                if (at < input.Length && input[at] == '"')
                {
                    int start = ++at;
                    bool escaped = false;
                    while (true)
                    {
                        int next = input.IndexOf('"', at);
                        if (next < 0) throw Invalid();
                        if (next + 1 < input.Length && input[next + 1] == '"')
                        {
                            escaped = true;
                            at = next + 2;
                            continue;
                        }
                        field = input[start..next];
                        if (escaped) field = field.Replace("\"\"", "\"");
                        at = next + 1;
                        break;
                    }
                }
                else
                {
                    int end = input.AsSpan(at).IndexOfAny(sep, '\r', '\n');
                    int start = at;
                    at = end < 0 ? input.Length : at + end;
                    field = input[start..at];
                    if (field.Contains('"')) throw Invalid();
                }
                row.Add(field);
                if (at == input.Length) break;
                char delimiter = input[at++];
                if (delimiter == sep) continue;
                if (delimiter is not ('\n' or '\r')) throw Invalid();
                if (delimiter == '\r' && at < input.Length && input[at] == '\n') at++;
                break;
            }
            lines.Add(row.ToArray());
        }
        return FromRows(lines);
    }

    internal static TextTable FromRows(List<string[]> data)
    {
        if (data.Count == 0) throw Invalid();
        var header = data[0].Select(h => h.Trim()).ToArray();
        if (header.Length is 0 or > 256 || header.Any(string.IsNullOrWhiteSpace) ||
            header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length ||
            (long)data.Count * header.Length > MaxCells) throw Invalid();
        data.RemoveAt(0);
        int bad = data.FindIndex(r => r.Length != header.Length);
        if (bad >= 0) throw new InvalidDataException(T("列数不一致，记录 ", "Column count mismatch at record ") + (bad + 2));
        return new(header, data);
    }

    internal static string Encode(string field, char separator = ',', bool safe = false)
    {
        var trimmed = field.AsSpan().TrimStart();
        if (safe && (field.Length > 0 && field[0] is '\t' or '\n' or '\r' ||
            !trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠')) field = "'" + field;
        return field.IndexOfAny([separator, '\r', '\n', '"']) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
    }
    internal string Delimited(char separator = '\t', bool safe = false)
    {
        var result = new StringBuilder();
        foreach (var row in Rows.Prepend(Headers))
            result.AppendLine(string.Join(separator, row.Select(x => Encode(x, separator, safe))));
        return result.ToString();
    }

    internal string Markdown()
    {
        string Line(IEnumerable<string> cells) => "| " + string.Join(" | ", cells.Select(c => c.Replace("|", "\\|").ReplaceLineEndings("<br>"))) + " |";
        var b = new StringBuilder().AppendLine(Line(Headers)).AppendLine(Line(Headers.Select(_ => "---")));
        foreach (var row in Rows) b.AppendLine(Line(row));
        return b.ToString();
    }

    internal List<TableChange> Compare(TextTable other, string keys, CancellationToken token = default)
    {
        string literal = keys.Trim();
        string[] fields = Headers.Contains(literal, StringComparer.OrdinalIgnoreCase) &&
            other.Headers.Contains(literal, StringComparer.OrdinalIgnoreCase) ? [literal] :
            keys.Split([',', '，', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0 || fields.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Length) throw Invalid();
        int[] Map(TextTable t) => fields.Select(f => Array.FindIndex(t.Headers, h => h.Equals(f, StringComparison.OrdinalIgnoreCase))).ToArray();
        var a = Map(this);
        var b = Map(other);
        if (a.Contains(-1) || b.Contains(-1)) throw new InvalidDataException(T("两份表中都必须包含匹配列。", "Key columns must exist in both tables."));
        var columns = Headers.Union(other.Headers, StringComparer.OrdinalIgnoreCase).Except(fields, StringComparer.OrdinalIgnoreCase)
            .Select(f => (Name: f, A: Array.FindIndex(Headers, h => h.Equals(f, StringComparison.OrdinalIgnoreCase)),
                B: Array.FindIndex(other.Headers, h => h.Equals(f, StringComparison.OrdinalIgnoreCase)))).ToArray();

        var changes = new List<TableChange>();
        Dictionary<string,int> Index(TextTable t, int[] map, bool left, out Dictionary<string,List<int>> repeated)
        {
            var result = new Dictionary<string,int>(Math.Min(65536, t.Rows.Count), StringComparer.Ordinal);
            repeated = new(StringComparer.Ordinal);
            for (int i = 0; i < t.Rows.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = t.Rows[i];
                bool empty = false;
                foreach (var k in map)
                    if (string.IsNullOrWhiteSpace(row[k])) { empty = true; break; }
                if (empty)
                {
                    changes.Add(new("empty", "—", string.Join(" + ", fields), left ? string.Join(" | ", row) : "", left ? "" : string.Join(" | ", row), left ? i + 2 : 0, left ? 0 : i + 2));
                    continue;
                }
                string id = map.Length == 1 ? row[map[0]] : string.Concat(map.Select(k => row[k].Length + "#" + row[k]));
                if (!result.TryAdd(id, i))
                {
                    if (!repeated.TryGetValue(id, out var bucket)) repeated.Add(id, bucket = [result[id]]);
                    bucket.Add(i);
                }
            }
            return result;
        }
        var left = Index(this, a, true, out var leftRepeated);
        var right = Index(other, b, false, out var rightRepeated);
        // Preserve source order and append only new keys without a third hash table.
        foreach (var key in left.Keys.Concat(right.Keys.Where(k => !left.ContainsKey(k))))
        {
            token.ThrowIfCancellationRequested();
            int prev = left.GetValueOrDefault(key, -1), next = right.GetValueOrDefault(key, -1);
            string label = a.Length == 1 ? key : prev >= 0 ? string.Join(" / ", a.Select(i => Rows[prev][i])) : string.Join(" / ", b.Select(i => other.Rows[next][i]));
            if (leftRepeated.ContainsKey(key) || rightRepeated.ContainsKey(key))
            {
                List<int>? l = leftRepeated.GetValueOrDefault(key) ?? (prev < 0 ? null : [prev]);
                List<int>? r = rightRepeated.GetValueOrDefault(key) ?? (next < 0 ? null : [next]);
                string RowsAt(List<int>? indexes) => indexes == null ? "" : string.Join(", ", indexes.Select(i => i + 2));
                static string Examples(string title,List<int>? indices,TextTable table)=>
                    string.Join(Environment.NewLine,(indices??[]).Take(12).Select(i=>title+" "+(i+2)+" · "+string.Join(" | ",table.Rows[i])));
                changes.Add(new("duplicate", label, T("行号", "Row numbers"), RowsAt(l), RowsAt(r), 0, 0){
                    DuplicateDetail=Examples(T("原表","Previous"),l,this)+Environment.NewLine+Examples(T("新表","Current"),r,other)
                        + (Math.Max(l?.Count??0,r?.Count??0)>12?Environment.NewLine+T("各列出前 12 条","First 12 per side"):"")
                });
                continue;
            }
            if (prev < 0) { changes.Add(new("new", label, "", "", string.Join(" | ", other.Rows[next]), 0, next + 2)); continue; }
            if (next < 0) { changes.Add(new("gone", label, "", string.Join(" | ", Rows[prev]), "", prev + 2, 0)); continue; }
            List<CellDelta>? deltas = null;
            foreach (var (field, x, y) in columns)
            {
                string? v = x < 0 ? null : Rows[prev][x], w = y < 0 ? null : other.Rows[next][y];
                if (v == w) continue;
                (deltas ??= []).Add(new(field,v,w));
            }
            if (deltas == null)
            {
                changes.Add(new("same",label,"","","",prev+2,next+2));
                continue;
            }
            var first = deltas[0];
            changes.Add(new("changed",label,
                deltas.Count == 1 ? first.Field : string.Join(" | ",deltas.Select(c=>c.Field)),
                deltas.Count == 1 ? first.Before ?? "∅" : string.Join(" | ",deltas.Select(c=>c.Before ?? "∅")),
                deltas.Count == 1 ? first.After ?? "∅" : string.Join(" | ",deltas.Select(c=>c.After ?? "∅")),
                prev+2,next+2){Cells=deltas.ToArray()});
        }
        return changes;
    }

    internal static TextTable Changes(IEnumerable<TableChange> changes) =>
        new([T("变化","Status"),T("匹配值","Key"),T("字段","Field"),T("旧值","Old"),T("新值","New"),
            T("原记录","Before row"),T("新记录","After row")],
            changes.Select(c => new[]{c.State,c.Key,c.Fields,c.Old,c.New,c.LeftRow>0?c.LeftRow.ToString():"",
                c.RightRow>0?c.RightRow.ToString():""}).ToList());
}
