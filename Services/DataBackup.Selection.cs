using System.IO;
using System.IO.Compression;
using System.Text.Json;
using TodoApp.Models;

namespace TodoApp.Services;

internal enum BackupPart { Todo, Category, Draft }
internal sealed record BackupChoice(BackupPart Kind, string Title, string Detail, object Source)
{
    public string Label => Loc.Get(Kind switch { BackupPart.Todo => "NavTodo", BackupPart.Category => "NavLaunch", _ => "Recovery.Draft" });
    public override string ToString() => $"{Label} · {Title}";
}

public static partial class DataBackup
{
    // Keep the validated archive open for reading until the user finishes selecting items.
    internal sealed class Selection : IDisposable
    {
        readonly ZipArchive _zip;
        readonly Dictionary<string, ZipArchiveEntry> _files;
        readonly Dictionary<string,List<ZipArchiveEntry>> _folders;
        readonly LauncherData _tools = new();
        readonly List<BackupChoice> _items = [];
        internal IReadOnlyList<BackupChoice> Items => _items;
        internal bool Verified { get; }

        internal Selection(string path)
        {
            var stream = File.OpenRead(path);
            try
            {
                var check = ValidateBackup(path);
                if (!check.IsValid) throw new InvalidDataException(check.ErrorMessage);
                _zip = new ZipArchive(stream,ZipArchiveMode.Read);
                Verified = ReadManifest(_zip) != null;
                _files = _zip.Entries.Where(e => e.Name.Length > 0).ToDictionary(e => NormalizeArchivePath(e.FullName),StringComparer.OrdinalIgnoreCase);
                _folders = _files.Where(p => p.Key.Contains('/')).GroupBy(p => p.Key[..p.Key.LastIndexOf('/')],StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key,g => g.Select(p => p.Value).ToList(),StringComparer.OrdinalIgnoreCase);
                if (_files.TryGetValue("todos.json",out var tasks))
                {
                    var roots = JsonSerializer.Deserialize(ReadEntryText(tasks),TodoJsonContext.Default.ListTodoItem) ?? [];
                    foreach (var root in roots)
                    {
                        if (root == null) continue;
                        TodoStorage.NormalizeAndMigrate(root);
                        AddTask(root,0);
                    }
                }
                if (_files.TryGetValue("tools.json",out var tools))
                {
                    string raw = ReadEntryText(tools);
                    using var doc = JsonDocument.Parse(raw,new() { CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true });
                    _tools = doc.RootElement.ValueKind == JsonValueKind.Array
                        ? new LauncherData { Categories = [new() { Items = JsonSerializer.Deserialize(raw,LauncherJsonContext.Default.ListLaunchItem) ?? [] }] }
                        : JsonSerializer.Deserialize(raw,LauncherJsonContext.Default.LauncherData) ?? new();
                    _tools.Categories ??= [];
                    _tools.Categories.RemoveAll(x => x == null);
                    LaunchWorkspace.Normalize(_tools);
                    foreach (var group in _tools.Categories)
                    {
                        group.Items ??= [];
                        group.Items.RemoveAll(x=>x==null);
                        string name = string.IsNullOrWhiteSpace(group.Name) ? Loc.Get("CatDefaultName") : group.Name;
                        var ids = group.Items.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        int plans = _tools.Workspaces.Count(p=>p.Steps.Count>0 && p.Steps.All(s=>ids.Contains(s.ItemId)));
                        string preview = string.Join(Environment.NewLine,group.Items.Take(40).Select(i=>i.Name));
                        _items.Add(new(BackupPart.Category,name,Loc.F("Parts.GroupInfo",group.Items.Count,plans)+Environment.NewLine+preview,group));
                    }
                }
                foreach (var (key,entry) in _files)
                {
                    var bits = key.Split('/');
                    bool saved = bits.Length == 3 && bits[0].Equals("saved-drafts",StringComparison.OrdinalIgnoreCase)
                        && Guid.TryParseExact(bits[1],"N",out _) && bits[2].Equals("draft.json",StringComparison.OrdinalIgnoreCase);
                    if (saved || key.Equals("md-drafts/draft.json",StringComparison.OrdinalIgnoreCase))
                    {
                        var data = JsonSerializer.Deserialize(ReadEntryText(entry), MdDraftJsonContext.Default.MdDraftData);
                        if (data != null && !string.IsNullOrWhiteSpace(data.Content))
                            AddDraft(key,data.Content);
                    }
                    else if (bits.Length == 3 && bits[0].Equals("journal",StringComparison.OrdinalIgnoreCase) &&
                             bits[1].Equals("notes",StringComparison.OrdinalIgnoreCase) &&
                             bits[2].EndsWith(".md",StringComparison.OrdinalIgnoreCase))
                        AddDraft(key,ReadEntryText(entry));
                    else if (bits.Length == 2 && bits[0].Equals("quick-notes",StringComparison.OrdinalIgnoreCase))
                    {
                        if (bits[1].EndsWith(".md",StringComparison.OrdinalIgnoreCase)) AddDraft(key,ReadEntryText(entry));
                        if (bits[1].Equals("capture.draft",StringComparison.OrdinalIgnoreCase))
                        {
                            string text = ReadEntryText(entry);
                            if (text.Length > 2 && text[0] is 'T' or 'N' && text[1]=='\n') AddDraft(key,text[2..]);
                        }
                    }
                }
            }
            catch { stream.Dispose(); throw; }
        }

        void AddDraft(string key, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            string preview = text[..Math.Min(600,text.Length)].Trim();
            string title = preview.Split(['\n','\r'],2)[0].TrimStart('#',' ');
            _items.Add(new(BackupPart.Draft,title,preview,key));
        }

        (int Tasks,int Images) AddTask(TodoItem item, int depth)
        {
            int tasks = 1;
            int images = _folders.GetValueOrDefault($"attachments/{item.Id:N}")?.Count ?? 0;
            int at = _items.Count;
            _items.Add(null!);
            foreach (var child in item.Children)
            {
                var res = AddTask(child,depth+1);
                tasks += res.Tasks;
                images += res.Images;
            }
            _items[at] = new(BackupPart.Todo,new string(' ',depth*2)+item.Text,Loc.F("Parts.TaskInfo",tasks,images)
                + Environment.NewLine + item.Details[..Math.Min(600,item.Details.Length)],item);
            return (tasks,images);
        }

        internal (LaunchCategory Group,List<LaunchWorkspace> Plans) CopyCategory(BackupChoice choice,LauncherData current)
        {
            if (!_items.Contains(choice) || choice.Source is not LaunchCategory original) throw new InvalidDataException();
            var group = new LaunchCategory { Name = UniqueName(choice.Title,current.Categories.Select(c=>c.Name)) };
            var remap = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in original.Items)
            {
                var copy = new LaunchItem { Name=item.Name??"", Path=item.Path??"", Arguments=item.Arguments??"",
                WorkingDir=item.WorkingDir??"", IconPath=item.IconPath??"", Aliases=item.Aliases };
                group.Items.Add(copy);
                if (!string.IsNullOrWhiteSpace(item.Id) && !remap.TryAdd(item.Id,copy.Id)) throw new InvalidDataException("Ambiguous shortcut ID.");
            }
            var plans = new List<LaunchWorkspace>();
            foreach (var plan in _tools.Workspaces)
            {
                if (plan.Steps.Count==0 || !plan.Steps.All(s=>remap.ContainsKey(s.ItemId))) continue;
                var name = UniqueName(plan.Name,current.Workspaces.Concat(plans).Select(w=>w.Name));
                plans.Add(new LaunchWorkspace { Name=name, Note=plan.Note, SmartListId=plan.SmartListId,
                    Steps=plan.Steps.Select(step=>step with { ItemId=remap[step.ItemId] }).ToList() });
            }
            return (group,plans);
        }

        static string UniqueName(string original,IEnumerable<string> existing)
        {
            var names=existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var label=Loc.F("Parts.CopyName",original);
            if (!names.Contains(label))return label;
            int i=2;
            while (names.Contains($"{label} {i}")) i++;
            return $"{label} {i}";
        }

        internal TodoItem CopyTask(BackupChoice choice)
        {
            if (!_items.Contains(choice) || choice.Source is not TodoItem original) throw new InvalidDataException();
            var model = TodoJsonContext.Default.TodoItem;
            var copy = JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(original,model),model)!;
            var dirs = new List<string>();
            try
            {
                foreach (var item in TodoTrash.Walk(copy))
                {
                    var prior=item.Id;
                    item.Id=Guid.NewGuid();
                    item.SpawnedNextId=null;
                    item.NextOccurrenceBaseline=null;
                    item.RecurrenceSpawned=false;
                    item.Remind=false;
                    item.SnoozedUntil=null;
                    if (!_folders.TryGetValue($"attachments/{prior:N}",out var files)) continue;
                    var destination=NewFolder("attachments",item.Id);
                    dirs.Add(destination);
                    CopyAssets(files,destination);
                }
                return copy;
            }
            catch
            {
                foreach (var dir in dirs) RemoveDraftCopy(dir);
                throw;
            }
        }

        internal SavedDraft CopyDraft(BackupChoice choice)
        {
            if (!_items.Contains(choice) || choice.Source is not string key || !_files.TryGetValue(key,out var entry))
                throw new InvalidDataException();
            var id=Guid.NewGuid();
            var text=ReadEntryText(entry);
            bool isDraft = key.EndsWith("/draft.json",StringComparison.OrdinalIgnoreCase);
            if (isDraft) text=JsonSerializer.Deserialize(text,MdDraftJsonContext.Default.MdDraftData)?.Content ?? "";
            else if (key.EndsWith("/capture.draft",StringComparison.OrdinalIgnoreCase)) text=text[2..];
            if (string.IsNullOrWhiteSpace(text))throw new InvalidDataException();
            var data=new MdDraftData { SavedAtUtcTicks=DateTime.UtcNow.Ticks, Content=text };
            var destination=NewFolder("saved-drafts",id);
            try
            {
                if (isDraft && _folders.TryGetValue(key[..key.LastIndexOf('/')] + "/assets",out var assets))
                    CopyAssets(assets,Directory.CreateDirectory(Path.Combine(destination,"assets")).FullName);
                AtomicFile.WriteChecked(Path.Combine(destination,"draft.json"),
                    JsonSerializer.Serialize(data,MdDraftJsonContext.Default.MdDraftData),null,createOnly:true);
                DataChanges.Record(AppPaths.DataDir);
                return new(id,data);
            }
            catch { RemoveDraftCopy(destination); throw; }
        }

        static string NewFolder(string area,Guid id)
        {
            var root=Path.Combine(AppPaths.DataDir,area);
            var folder=Path.Combine(root,id.ToString("N"));
            if (FsWalk.IsExistingLink(root)||FsWalk.IsExistingLink(folder)||Directory.Exists(folder))throw new IOException("Unsafe restore destination.");
            Directory.CreateDirectory(folder);
            return folder;
        }

        static void CopyAssets(List<ZipArchiveEntry> files,string destination)
        {
            if (FsWalk.IsExistingLink(destination))throw new IOException("Unexpected link.");
            foreach (var file in files)
            {
                string name=NormalizeArchivePath(file.FullName).Split('/')[^1];
                if (!Attachments.IsValidFileName(name) || !string.Equals(name.TrimEnd('.',' '),name,StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid asset name.");
                using var input=file.Open();
                using var output=new FileStream(Path.Combine(destination,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                CopyAndHash(input,output,file.Length);
                output.Flush(true);
            }
        }

        // Only our freshly allocated, uniquely named copy can be cleaned up.
        static void RemoveDraftCopy(string directory)
        {
            try
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory),"N",out _) || FsWalk.IsExistingLink(directory)) return;
                var parent=Path.GetDirectoryName(directory);
                if (parent!=Path.Combine(AppPaths.DataDir,"saved-drafts") && parent!=Path.Combine(AppPaths.DataDir,"attachments")) return;
                if (!FsWalk.IsExistingLink(parent)) Directory.Delete(directory,true);
            }
            catch (Exception ex) {AppLog.Warn("Backup.CopyCleanup","Could not discard incomplete item.",ex);}
        }

        internal static void RollBackAssets(TodoItem task)
        {
            foreach(var node in TodoTrash.Walk(task))
                RemoveDraftCopy(Path.Combine(AppPaths.DataDir,"attachments",node.Id.ToString("N")));
        }

        public void Dispose() => _zip.Dispose();
    }
}
