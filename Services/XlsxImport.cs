using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal static class XlsxImport
{
    const int XmlLimit = 40 * 1024 * 1024;
    static XmlReader Reader(ZipArchiveEntry entry)
    {
        if (entry.Length > XmlLimit) throw TextTable.Invalid();
        return XmlReader.Create(entry.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = XmlLimit,
            IgnoreComments = true,
            CloseInput = true
        });
    }

    internal static TextTable Load(string file, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > 5000) throw TextTable.Invalid();
        XElement? Read(string name)
        {
            if (zip.GetEntry(name) is not { } part) return null;
            if (part.Length > 10 * 1024 * 1024) throw TextTable.Invalid();
            using var xml = Reader(part);
            return XElement.Load(xml);
        }
        var workbook = Read("xl/workbook.xml") ?? throw TextTable.Invalid();
        var sheet = workbook.Descendants().FirstOrDefault(x => x.Name.LocalName == "sheet" &&
            (x.Attribute("state")?.Value is null or "visible")) ?? throw TextTable.Invalid();
        var id = sheet.Attributes().FirstOrDefault(x => x.Name.LocalName == "id")?.Value;
        var rel = Read("xl/_rels/workbook.xml.rels")?.Elements().FirstOrDefault(e => (string?)e.Attribute("Id") == id);
        string dest = (string?)rel?.Attribute("Target") ?? throw TextTable.Invalid();
        var target = dest.StartsWith('/') ? dest[1..] : "xl/" + dest;
        if (!target.StartsWith("xl/worksheets/", StringComparison.Ordinal) || target.Contains("..") ||
            zip.GetEntry(target) is not { } sheetData) throw TextTable.Invalid();

        static string Text(XElement node) => string.Concat(node.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } strings)
        {
            using var xml = Reader(strings);
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "si") continue;
                token.ThrowIfCancellationRequested();
                if (shared.Count >= TextTable.MaxCells) throw TextTable.Invalid();
                using var sub = xml.ReadSubtree();
                shared.Add(Text(XElement.Load(sub)));
            }
        }
        var styles = Read("xl/styles.xml");
        var patterns = new Dictionary<string, string>();
        foreach (var f in styles?.Descendants().Where(e => e.Name.LocalName == "numFmt") ?? [])
            patterns[(string?)f.Attribute("numFmtId") ?? ""] = (string?)f.Attribute("formatCode") ?? "";
        var formats = styles?.Elements().FirstOrDefault(e => e.Name.LocalName == "cellXfs")?.Elements()
            .Select(e => (string?)e.Attribute("numFmtId") ?? "").ToArray() ?? [];
        var data = new List<string[]>();
        long chars = 0;
        using var input = Reader(sheetData);
        while (input.Read())
        {
            if (input.NodeType != XmlNodeType.Element || input.LocalName != "row") continue;
            token.ThrowIfCancellationRequested();
            using var tree = input.ReadSubtree();
            var row = XElement.Load(tree);
            var line = new List<string>();
            foreach (var cell in row.Elements().Where(c => c.Name.LocalName == "c"))
            {
                string pos = (string?)cell.Attribute("r") ?? "";
                int col = 0;
                foreach (char letter in pos.TakeWhile(char.IsAsciiLetter))
                {
                    col = col * 26 + char.ToUpperInvariant(letter) - 'A' + 1;
                    if (col > 256) throw TextTable.Invalid();
                }
                while (line.Count < col - 1) line.Add("");
                if (col != 0 && col != line.Count + 1 || line.Count >= 256) throw TextTable.Invalid();
                string? value = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                if (value == null && cell.Elements().Any(e => e.Name.LocalName == "f"))
                    throw new InvalidDataException(T("公式没有缓存值，请先导出 CSV。", "Formula has no cached result. Export CSV first."));
                string? kind = (string?)cell.Attribute("t");
                string text = kind switch
                {
                    "s" => int.TryParse(value, out int s) && s >= 0 && s < shared.Count ? shared[s] : throw TextTable.Invalid(),
                    "inlineStr" => Text(cell),
                    "b" => value == "1" ? "TRUE" : "FALSE",
                    _ => value ?? ""
                };
                if (kind is null or "n" && int.TryParse((string?)cell.Attribute("s"), out int style) && style >= 0 && style < formats.Length &&
                    patterns.TryGetValue(formats[style], out string? mask) && mask.Length is > 0 and < 64 &&
                    mask.All(c => c == '0') && text.Length > 0 && text.All(char.IsAsciiDigit)) text = text.PadLeft(mask.Length, '0');
                chars += text.Length;
                if (chars > TextTable.MaxChars) throw TextTable.Invalid();
                line.Add(text);
            }
            if (line.Count == 0 || line.All(string.IsNullOrEmpty)) continue;
            if (data.Count > 0)
            {
                if ((data.Count + 1L) * data[0].Length > TextTable.MaxCells) throw TextTable.Invalid();
                while (line.Count < data[0].Length) line.Add("");
                while (line.Count > data[0].Length && line[^1].Length == 0) line.RemoveAt(line.Count - 1);
            }
            data.Add(line.ToArray());
        }
        return TextTable.FromRows(data);
    }
}
