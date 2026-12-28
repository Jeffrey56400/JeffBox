using System.IO;
using System.Text.Unicode;
using System.Windows.Media.Imaging;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record FilePreview(string Heading, string Text, BitmapSource? Picture = null)
{
    internal bool IsExcerpt { get; init; }

    internal readonly record struct LineDifference(int Row, int From, int BeforeLength, int To, int AfterLength);

    internal static (string Before,string After) Context(string first,string second,LineDifference change)
    {
        var before=first.AsSpan(change.From,change.BeforeLength);
        var after=second.AsSpan(change.To,change.AfterLength);
        int shared=0;
        while(shared<Math.Min(before.Length,after.Length) && before[shared]==after[shared])shared++;
        string Slice(string text,int offset,int length)
        {
            if(length==0)
            {
                if(offset==text.Length)
                {
                    int lines=0;
                    foreach(var line in text.AsSpan().EnumerateLines())lines++;
                    if(change.Row>lines)return T("（没有此行）","(missing line)");
                }
                return T("（空行）","(empty line)");
            }
            int at=Math.Max(0,shared-12);
            if(at>0 && char.IsLowSurrogate(text[offset+at]))at--;
            int size=Math.Min(length-at,90);
            if(size>0 && char.IsHighSurrogate(text[offset+at+size-1]))size--;
            return (at>0?"…":"")+text.Substring(offset+at,size)+(at+size<length?"…":"");
        }
        return (Slice(first,change.From,before.Length),Slice(second,change.To,after.Length));
    }

    internal static List<LineDifference> Differences(string first, string second) =>
        PreviewAlignment.Compare(first,second).Changes.Select(c=>c.Range).ToList();

    internal static string Shorten(string text,int length)
    {
        if(text.Length<=length)return text;
        if(length>0 && char.IsHighSurrogate(text[length-1]))length--;
        return text[..length];
    }
    internal static string Type(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" => "image",
        ".csv" or ".tsv" or ".xlsx" => "table",
        ".txt" or ".md" or ".markdown" or ".cs" or ".py" or ".log" or ".xml" or ".json" or ".srt" or ".vtt" or ".ini" or ".yml" or ".yaml" => "text",
        ".mp3" or ".wav" or ".aac" or ".m4a" or ".flac" or ".mp4" or ".wma" => "audio",
        _ => "file"
    };

    internal static FilePreview Read(string input, CancellationToken token)
    {
        var file = LocalPath(input);
        LocalFiles.Validate(file);
        var info = new FileInfo(file);
        if (!info.Exists) throw new FileNotFoundException(Loc.Get("Box.Missing"));
        if ((info.Attributes & FileAttributes.Offline) != 0) throw new IOException(T("请先将文件下载到本地。", "Make the file available locally first."));
        token.ThrowIfCancellationRequested();
        string label = info.Name + " · " + Size(info.Length);
        if (Type(file) == "image")
        {
            using var stream = File.OpenRead(file);
            var header = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int w = header.PixelWidth, h = header.PixelHeight;
            ToolRaster.Check(w, h);
            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (w >= h) bitmap.DecodePixelWidth = Math.Min(1200, w); else bitmap.DecodePixelHeight = Math.Min(1200, h);
            bitmap.StreamSource = stream;
            bitmap.EndInit(); bitmap.Freeze(); token.ThrowIfCancellationRequested();
            return new(label, $"{w} × {h}", bitmap);
        }
        string? warning=null;
        if (Type(file) == "table" && info.Length <= 2 * 1024 * 1024)
        {
            try
            {
                var table = TextTable.FromFile(file, token);
                var records = table.Rows.Take(30).Prepend(table.Headers);
                string Value(string x) => Shorten(x,120).ReplaceLineEndings(" ") + (x.Length>120?"…":"");
                string body = string.Join(Environment.NewLine, records.Select(row => string.Join("    │    ", row.Take(12).Select(Value))));
                return new(label, T("前 30 行、12 列以内", "Up to 30 rows and 12 columns") + " · " + table.Rows.Count + " × " + table.Headers.Length +
                    Environment.NewLine + body){IsExcerpt=true};
            }
            catch(InvalidDataException) when (!file.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase))
            {
                warning=T("表格格式异常 · 显示原文","Malformed table · showing source");
            }
        }
        if (Type(file) == "text" || Type(file) == "table" && !file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            using var stream=File.OpenRead(file);
            const int limit=4*32769;
            var bytes=new byte[Math.Min(stream.Length,limit+1)];
            int used=stream.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
            if(used>limit)
            {
                used=limit;
                int boundary=used;
                while(boundary>limit-3 && (bytes[boundary]&0xC0)==0x80)boundary--;
                // Only realign UTF-8. A byte at this offset may be part of a UTF-16/32 code unit.
                if(boundary<used && Utf8.IsValid(bytes.AsSpan(0,boundary)))used=boundary;
            }
            if(used!=bytes.Length)Array.Resize(ref bytes,used);
            var decoded=MdFileIo.DecodeSmart(bytes);
            string raw=Shorten(decoded.Text,32768);
            token.ThrowIfCancellationRequested();
            if (!raw.Contains('\0')) return new(label+" · "+decoded.Encoding.WebName+(warning==null?"":" · "+warning),
                raw + (decoded.Text.Length>32768 || used<stream.Length ? Environment.NewLine + "… " + T("已截取前 32 K 字符", "First 32 K characters") : "")){IsExcerpt=true};
        }
        return new(label, T("仅预览属性", "Properties only") + Environment.NewLine +
            info.LastWriteTime.ToString("g") + Environment.NewLine + file);
    }
}

internal sealed record ToolRoute(string Id, ToolInput Input)
{
    internal static ToolRoute[] ForFiles(IEnumerable<string> raw)
    {
        var files = raw.Select(LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0 || files.Length > 2000) return [];
        var kinds = files.Select(FilePreview.Type).Distinct().ToList();
        var input = new ToolInput(Files: files, Source: "handoff");
        var ids = new List<string>();
        if (kinds.SequenceEqual(["table"]) && files.Length == 2) ids.Add("Tables");
        if (kinds.SequenceEqual(["image"]) && files.Length <= 100)
        {
            ids.Add("Images"); ids.Add("Guide");
            if (files.Length == 1) ids.Add("Pin");
        }
        if (kinds.SequenceEqual(["table"]) && files.Length == 1) ids.Add("Chart");
        if (files.Length == 1 && (kinds[0] == "audio" || Path.GetExtension(files[0]).ToLowerInvariant() is ".srt" or ".vtt")) ids.Add("Speech");
        if (files.Length == 1 && (kinds[0] == "image" || Path.GetExtension(files[0]).Equals(".pdf", StringComparison.OrdinalIgnoreCase))) ids.Add("Warranty");
        ids.Add("Peek"); ids.Add("Organize");
        if (files.Length == 1) ids.Add("Share");
        ids.Add("Actions");
        return ids.Select(id => new ToolRoute(id, input)).ToArray();
    }
}
