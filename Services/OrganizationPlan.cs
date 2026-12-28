using System.IO;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal enum FileGrouping { Flat, Month, Extension }
internal sealed record OrganizeStep(string Source, string Destination, long Bytes, long Stamp, bool Conflict,string Digest)
{
    public string OldName=>Path.GetFileName(Source);
    public string NewName=>(Conflict?"⚠  ":"")+Path.GetFileName(Destination);
    public string Description=>Source+Environment.NewLine+"→ "+Destination;
    public override string ToString() => (Conflict ? "⚠  " : "") + Path.GetFileName(Source) + "   →   " + Destination;
}

internal sealed class OrganizationPlan
{
    internal IReadOnlyList<OrganizeStep> Rows { get; }
    internal bool Originals { get; }

    internal OrganizationPlan(IEnumerable<string> paths, string folder, string prefix, bool date, bool number,
        bool keepName, FileGrouping group, bool originals,CancellationToken token=default)
    {
        Originals = originals;
        var files = paths.Select(LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length is 0 or > 2000) throw new InvalidDataException(T("请选择 1 至 2,000 个文件。", "Choose 1 to 2,000 files."));
        string? target = originals ? null : LocalPath(folder);
        if (target != null && !Directory.Exists(target)) throw new DirectoryNotFoundException(target);
        var rows = new List<OrganizeStep>();
        int index = 0;
        foreach (var source in files)
        {
            LocalFiles.Validate(source);
            var file = new FileInfo(source);
            if (!file.Exists) throw new FileNotFoundException(source);
            index++;
            var path = target ?? file.DirectoryName!;
            if (group != FileGrouping.Flat)
                path = Path.Combine(path, Leaf(group == FileGrouping.Month ? file.LastWriteTime.ToString("yyyy-MM") :
                    file.Extension.Length > 1 ? file.Extension[1..].ToUpperInvariant() : "Other"));
            var name = string.Join("_", new[]{prefix.Trim(),date?file.LastWriteTime.ToString("yyyyMMdd"):"",
                number?index.ToString("D3"):"",keepName?Path.GetFileNameWithoutExtension(source):""}.Where(v => v.Length != 0));
            if (name.Length == 0) throw new InvalidDataException(T("需要有效的命名规则。", "Choose a naming rule."));
            var dest = Path.Combine(path, Leaf(name + file.Extension));
            LocalFiles.Validate(dest);
            using var input=File.OpenRead(source);
            rows.Add(new(source,dest,file.Length,file.LastWriteTimeUtc.Ticks,File.Exists(dest)||Directory.Exists(dest),FileStamp.Hash(input,null,token)));
        }
        var repeated = rows.GroupBy(s => s.Destination, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Rows = rows.Select(s => repeated.Contains(s.Destination) ? s with { Conflict = true } : s).ToList();
    }

    static void Inspect(OrganizeStep step)
    {
        LocalFiles.Validate(step.Source);
        LocalFiles.Validate(step.Destination);
        var f = new FileInfo(step.Source);
        if (step.Conflict || !f.Exists || f.Length != step.Bytes || f.LastWriteTimeUtc.Ticks != step.Stamp)
            throw new IOException(T("文件变化或重名", "File changed or name in use") + " · " + step.Source);
        ExpectNew(step.Destination);
    }

    internal StudioResult Receipt()=>new(Guid.NewGuid(),DateTime.Now,"Organize",
        (Originals?T("移动","Moved"):T("复制","Copied"))+" · "+Rows.Count,Rows.Select(r=>r.Destination).ToArray(),
        Rows.Select(r=>new FileAction(r.Source,r.Destination,r.Digest,File.GetCreationTimeUtc(r.Destination).Ticks)).ToArray(),Originals);

    internal Func<CancellationToken, bool> Apply(CancellationToken token)
    {
        foreach (var row in Rows) { token.ThrowIfCancellationRequested(); Inspect(row); }
        var completed = new List<(OrganizeStep Row, string Digest)>();
        bool RollBack(CancellationToken cancel)
        {
            foreach (var (step, digest) in completed)
            {
                cancel.ThrowIfCancellationRequested();
                LocalFiles.Validate(step.Destination);
                if (Originals)
                {
                    LocalFiles.Validate(step.Source);
                    if (File.Exists(step.Source) || Directory.Exists(step.Source)) return false;
                }
                if (MdFileIo.DiskDigest(step.Destination) != digest) return false;
            }
            for (int i = completed.Count - 1; i >= 0; i--)
            {
                var (step, digest) = completed[i];
                if (MdFileIo.DiskDigest(step.Destination) != digest) return false;
                if (Originals) File.Move(step.Destination, step.Source, false);
                else File.Delete(step.Destination);
                completed.RemoveAt(i);
            }
            return true;
        }

        try
        {
            foreach (var step in Rows)
            {
                token.ThrowIfCancellationRequested();
                Inspect(step);
                Directory.CreateDirectory(Path.GetDirectoryName(step.Destination)!);
                LocalFiles.Validate(step.Destination);
                string hash = "";
                if (Originals)
                {
                    using (var s = File.OpenRead(step.Source)) hash = FileStamp.Hash(s, null, token);
                    if(hash!=step.Digest)throw new IOException(Loc.Get("Box.Stale")+" · "+step.Source);
                    Inspect(step);
                    File.Move(step.Source, step.Destination, false);
                }
                else
                {
                    using var s = File.OpenRead(step.Source);
                    ToolFiles.Create(step.Destination, d =>{
                        hash=FileStamp.Hash(s,d,token);
                        if(hash!=step.Digest)throw new IOException(Loc.Get("Box.Stale")+" · "+step.Source);
                    });
                }
                completed.Add((step, hash));
            }
            return RollBack;
        }
        catch (Exception ex)
        {
            if (!RollBack(CancellationToken.None)) throw new IOException(T("无法全部回退，请核对预览中的文件。", "Incomplete rollback. Check files in the preview."), ex);
            throw;
        }
    }
}
