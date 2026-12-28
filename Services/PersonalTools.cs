using System.Globalization;
using System.IO;
using System.Text;
using TodoApp.Models;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record LoanEntry(string Borrower,DateTime? Due,DateTime Returned);

internal sealed record LifeItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Model { get; init; } = "";
    public string Location { get; init; } = "";
    public string Person { get; init; } = "";
    public string Notes { get; init; } = "";
    public string? Receipt { get; init; }
    public string? Photo { get; init; }
    public List<LoanEntry> Loans {get;init;}=[];
    public Dictionary<string,DateTime> Deferred {get;init;}=[];
    internal LifeItem Return(DateTime at)=>this with
    {
        Returned=at,Loans=[new(Person,LoanBy,at),..Loans.Take(499)]
    };
    public DateTime? Purchased { get; init; }
    public DateTime? ReturnBy { get; init; }
    public DateTime? Warranty { get; init; }
    public DateTime? Renewal { get; init; }
    public DateTime? LoanBy { get; init; }
    public DateTime? Returned { get; init; }
    public override string ToString() => Name + "    " + Location + (Person.Length > 0 ? " · " + (Returned == null ? Person : T("已归还", "Returned")) : "");
    internal string Key(string action) => Id.ToString("N") + "/" + action;
    internal IEnumerable<(string Type, string Action, DateTime When)> Dates()
    {
        if (ReturnBy is DateTime r) yield return ("return", T("退换期限", "Return window"), r.Date);
        if (Warranty is DateTime w) yield return ("warranty", T("保修到期", "Warranty ends"), w.Date);
        if (Renewal is DateTime s) yield return ("renewal", T("续费", "Renewal"), s.Date);
        if (LoanBy is DateTime l && Returned == null && Person.Length > 0) yield return ("loan", T("收回借物", "Collect loan") + " · " + Person, l.Date);
    }

    internal static string ReceiptFile(string leaf)
    {
        if (Leaf(leaf) != leaf || Path.GetExtension(leaf).ToLowerInvariant() is not (".pdf" or ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp"))
            throw new InvalidDataException(T("票据仅支持 PDF 和图片。", "Use PDF or images for receipts."));
        var full = Path.Combine(AppPaths.DataDir, "journal", "receipts", leaf);
        LocalFiles.Validate(full);
        return full;
    }

    internal static string Archive(string input, CancellationToken token)
    {
        string source = LocalPath(input);
        LocalFiles.Validate(source);
        var leaf = Guid.NewGuid().ToString("N") + Path.GetExtension(source).ToLowerInvariant();
        var dest = ReceiptFile(leaf);
        using var stream = File.OpenRead(source);
        if (stream.Length > 32 * 1024 * 1024 || stream.Length == 0) throw new InvalidDataException(T("凭证应为 1 字节至 32 MiB。", "Receipt limit: 1 byte to 32 MiB."));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        Create(dest, s => FileStamp.Hash(stream, s, token));
        DataChanges.Record(AppPaths.DataDir);
        return leaf;
    }
}

internal sealed record Bill(Guid Id, string Book, string Name, string Payer, long Cents, string[] Participants, DateTime Created)
{
    public string Memo { get; init; } = "";
    public int[]? Weights { get; init; }
    public int Kind {get;init;}
    internal string KindText=>Kind switch{1=>T("退款","Refund"),2=>T("已转账","Paid back"),_=>T("支出","Expense")};
    internal string Names=>string.Join(", ",Participants.Select((n,i)=>Weights!=null && Weights[i]!=1?n+"*"+Weights[i]:n));
    public override string ToString() => KindText+"  ·  "+Name + "  ·  " + Money(Cents) + "  ·  " + Payer + "  /  " + Names + (Memo.Length == 0 ? "" : "   ·   " + Memo);
    internal long Portion(int index) => Portions()[index];
    internal long[] Portions()
    {
        if (Participants is not {Length: >0 and <=100} || Cents is <1 or >100000000000 || Kind is <0 or >2)
            throw new InvalidDataException(Loc.Get("Actions.Failed"));
        var shares=new long[Participants.Length];
        if(Kind==2)return shares;
        int sign=Kind==1?-1:1;
        if(Weights==null)
        {
            long whole=Cents/shares.Length, remainder=Cents%shares.Length;
            for(int i=0;i<shares.Length;i++)shares[i]=sign*(whole+(i<remainder?1:0));
            return shares;
        }
        if(Weights.Length!=shares.Length || Weights.Any(w=>w is <1 or >10000))throw new InvalidDataException(Loc.Get("Actions.Failed"));
        long sum=Weights.Sum(w=>(long)w), rest=Cents;
        var rank=new (long Remainder,int Index)[shares.Length];
        for(int i=0;i<shares.Length;i++)
        {
            long weighted=Cents*Weights[i];
            shares[i]=sign*(weighted/sum);
            rest-=weighted/sum;
            rank[i]=(-(weighted%sum),i);
        }
        if(rest>0)
        {
            Array.Sort(rank);
            for(int i=0;i<rest;i++)shares[rank[i].Index]+=sign;
        }
        return shares;
    }
    internal static string Money(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    internal static Bill Create(string book, string title, string payer, string raw, string people,int kind=0)
    {
        var names = people.Split([',', '，', '、', ';', '；', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var weights=Enumerable.Repeat(1,names.Length).ToArray();
        for(int i=0;i<names.Length;i++)
        {
            int pos=names[i].LastIndexOf('*');if(pos<0)continue;
            if(!int.TryParse(names[i][(pos+1)..],NumberStyles.None,CultureInfo.InvariantCulture,out weights[i]) || weights[i] is <1 or >10000)
                throw new InvalidDataException(T("权重需为 1–10000 的整数。","Use positive weights up to 10000."));
            names[i]=names[i][..pos].Trim();
        }
        if(kind is <0 or >2 || names.Any(string.IsNullOrWhiteSpace) ||
            kind==2 && (names.Length!=1 || names[0].Equals(payer.Trim(),StringComparison.OrdinalIgnoreCase) || weights.Any(w=>w!=1)))
            throw new InvalidDataException(T("转账请填一位不同的收款人。","Enter a single, different payee."));
        if (names.Length is 0 or > 100 || names.Any(n => n.Length > 50) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            string.IsNullOrWhiteSpace(book) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(payer) ||
            !decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount) ||
            amount < .01m || amount > 1_000_000_000m || decimal.Round(amount, 2) != amount)
            throw new InvalidDataException(T("请核对账本、项目、付款人、参与人和两位小数以内的正数金额。参与人不可重复。",
                "Check names, unique participants and a positive amount with at most two decimal places."));
        return new(Guid.NewGuid(), book.Trim(), title.Trim(), payer.Trim(), (long)(amount * 100), names, DateTime.Now){Kind=kind,Weights=weights.All(w=>w==1)?null:weights};
    }
}

internal sealed record Settlement(Dictionary<string, long> Paid, Dictionary<string, long> Share, List<(string From, string To, long Cents)> Transfers)
{
    internal static Settlement Compute(IEnumerable<Bill> bills)
    {
        var paid = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var shares = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in bills)
        {
            if (b.Cents is < 1 or > 100000000000 || b.Participants is not { Length: > 0 } ||
                b.Participants.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException(Loc.Get("Actions.Failed"));
            if(b.Kind is <0 or >2 || b.Participants.Length>100 || b.Kind==2 && b.Participants.Length!=1)
                throw new InvalidDataException(Loc.Get("Actions.Failed"));
            paid[b.Payer]=checked(paid.GetValueOrDefault(b.Payer)+(b.Kind==1?-b.Cents:b.Cents));
            if(b.Kind==2)
            {
                string to=b.Participants.Single();
                paid[to]=checked(paid.GetValueOrDefault(to)-b.Cents);
                continue;
            }
            var allocation=b.Portions();
            for (int i = 0; i < b.Participants.Length; i++)
            {
                var name = b.Participants[i];
                var part = allocation[i];
                shares[name] = checked(shares.GetValueOrDefault(name) + part);
                paid.TryAdd(name, 0);
            }
        }
        var net = paid.Select(p => (p.Key, Amount: p.Value - shares.GetValueOrDefault(p.Key))).ToList();
        var creditors = net.Where(x => x.Amount > 0).OrderByDescending(x => x.Amount).ToArray();
        var moves = new List<(string, string, long)>();
        int at = 0;
        foreach (var row in net.Where(x => x.Amount < 0).OrderBy(x => x.Amount))
        {
            long owed = -row.Amount;
            while (owed > 0)
            {
                long value = Math.Min(owed, creditors[at].Amount);
                moves.Add((row.Key, creditors[at].Key, value));
                owed -= value;
                creditors[at].Amount -= value;
                if (creditors[at].Amount == 0) at++;
            }
        }
        return new(paid, shares, moves);
    }

    internal string Report(string name, IReadOnlyList<Bill> items)
    {
        var rows = Paid.Select(p =>
        {
            long share = Share.GetValueOrDefault(p.Key);
            return new[] { p.Key, Bill.Money(p.Value), Bill.Money(share), Bill.Money(p.Value - share) };
        }).ToList();
        var table = new TextTable([T("成员", "Member"), T("已付", "Paid"), T("应摊", "Share"), T("净额", "Net")], rows);
        var b = new StringBuilder("# " + name + " · " + Bill.Money(Paid.Values.Sum())).AppendLine().AppendLine()
            .AppendLine(table.Markdown()).AppendLine("## " + T("结算建议", "Settlement"));
        if (Transfers.Count == 0) b.AppendLine(T("已结清", "Settled"));
        foreach (var t in Transfers) b.AppendLine("- " + t.From + " → " + t.To + "  " + Bill.Money(t.Cents));
        b.AppendLine().AppendLine("## " + T("明细", "Expenses"));
        var entries = items.Select(item =>
        {
            var portions=item.Portions();
            return new[]{item.KindText+" · "+item.Name,item.Payer,Bill.Money(item.Cents),
                item.Kind==2?"→ "+item.Participants[0]:string.Join(", ",item.Participants.Select((person,i)=>person+" "+Bill.Money(portions[i]))),item.Memo};
        }).ToList();
        b.AppendLine().AppendLine(new TextTable([T("项目","Expense"),T("付款人","Paid by"),T("金额","Amount"),T("每人实摊","Share per person"),
            T("备注","Notes")], entries).Markdown());
        return b.ToString();
    }
}

internal sealed record StudyCard(Guid Id, string Question, string Answer, string Tags, DateTime Due, int Days = 0, int Reviews = 0, NoteLink? Note = null)
{
    public DateTime? LastReview{get;init;}
    public int Mistakes{get;init;}
    internal StudyCard Rate(int rating, DateTime now)
    {
        int days = rating switch { 0 => 0, 1 => 1, 2 => Math.Clamp(2 * Math.Clamp(Days, 0, 365), 3, 365), _ => throw new ArgumentOutOfRangeException(nameof(rating)) };
        return this with { Due = days == 0 ? now.AddMinutes(10) : now.Date.AddDays(days), Days = days, Reviews = Reviews + 1,LastReview=now,Mistakes=Mistakes+(rating==0?1:0) };
    }
    public override string ToString() => Due.ToString("MM/dd HH:mm") + "  ·  " + Question.ReplaceLineEndings(" ") + (Tags.Length > 0 ? "   " + Tags : "");
}

internal sealed record WebCut(string Title, string Address, DateTime Saved, string LeafName)
{
    public string Domain => Uri.TryCreate(Address, UriKind.Absolute, out var url) ? url.IdnHost : "";
    public override string ToString() => Title + "   ·   " + Domain + "   ·   " + Saved.ToString("yyyy-MM-dd");
    internal static string? SourceUrl(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        foreach (string line in html[..Math.Min(html.Length, 8192)].ReplaceLineEndings("\n").Split('\n').Take(12))
        {
            if (!line.StartsWith("SourceURL:", StringComparison.OrdinalIgnoreCase)) continue;
            string value = line[10..].Trim();
            return InboxClip.IsWeb(value) ? value : null;
        }
        return null;
    }
    internal static WebCut Save(LocalRecord<List<WebCut>> records, string title, string address, string quote, string annotation)
    {
        if (!InboxClip.IsWeb(address) || address.Length > 8192 || string.IsNullOrWhiteSpace(quote))
            throw new InvalidDataException(T("请核对 HTTP(S) 来源和摘录内容。", "Check the HTTP(S) source and excerpt."));
        var uri = new Uri(address);
        var stamp = DateTime.Now;
        title = string.IsNullOrWhiteSpace(title) ? uri.IdnHost : title.Trim().ReplaceLineEndings(" ");
        var clip = new WebCut(title, address, stamp, NewName("clip", ".md"));
        string text = "# " + title + "\n\n" + T("来源", "Source") + " · [" + uri.IdnHost + "](" +
            uri.AbsoluteUri.Replace("(", "%28").Replace(")", "%29") + ")  \n" + stamp.ToString("yyyy-MM-dd HH:mm") +
            "\n\n> " + quote.Trim().ReplaceLineEndings("\n> ") + (string.IsNullOrWhiteSpace(annotation) ? "" : "\n\n## " + T("批注", "Notes") + "\n\n" + annotation.Trim());
        var note = JournalNote.Read(clip.LeafName);
        var undo = note.Write(note.Compose(text));
        try { records.Save([clip, .. records.Value]); }
        catch { undo(); throw; }
        return clip;
    }
}
