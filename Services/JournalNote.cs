using System.IO;
using System.Text;

namespace TodoApp.Services;

internal sealed record JournalNote(string PathName, string Text, Encoding Encoding, string Version)
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal static string Folder(string name)
    {
        if (name is not ("notes" or "attachments" or "undo")) throw new ArgumentException(nameof(name));
        var root = Path.Combine(AppPaths.DataDir, "journal");
        var folder = name == "attachments" ? Path.Combine(Folder("notes"), name) : Path.Combine(root, name);
        if (FsWalk.IsExistingLink(root) || FsWalk.IsExistingLink(folder)) throw new IOException("Unsafe journal folder.");
        return folder;
    }

    internal static string FilePath(string leaf)
    {
        if (!leaf.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            leaf != Path.GetFileName(leaf) || leaf.Length > 180)
            throw new InvalidDataException("Invalid journal filename.");
        return Path.Combine(Folder("notes"), leaf);
    }

    internal static JournalNote Read(string leaf)
    {
        string file = FilePath(leaf);
        if (FsWalk.IsExistingLink(file)) throw new IOException("Unsafe note.");
        if (!File.Exists(file)) return new(file, "", MdFileIo.Utf8NoBom, "missing");
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException(Loc.Get("Box.Large"));
        string version = MdFileIo.DiskDigest(file);
        var (text, encoding) = MdFileIo.ReadSmart(file);
        if (version != MdFileIo.DiskDigest(file)) throw new MdConflictException();
        // Appending must never reinterpret malformed input or change existing bytes.
        var bytes = File.ReadAllBytes(file);
        if (!bytes.AsSpan().SequenceEqual([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]))
            throw new InvalidDataException(Loc.Get("Box.Encoding"));
        return new(file, text, encoding, version);
    }

    internal string Compose(string markdown)
    {
        string line = Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string prefix = Text.Length == 0 ? "" : Text.EndsWith(line + line, StringComparison.Ordinal)
            ? Text : Text + (Text.EndsWith(line, StringComparison.Ordinal) ? line : line + line);
        return prefix + markdown.TrimEnd().ReplaceLineEndings(line) + line;
    }

    internal void Verify(string version)
    {
        if (FilePath(Path.GetFileName(PathName)) != PathName || FsWalk.IsExistingLink(PathName) ||
            MdFileIo.DiskDigest(PathName) != version) throw new MdConflictException();
    }

    internal Func<bool> Write(string next) => Write(next, out _);

    internal Func<bool> Write(string next, out string revision)
    {
        Verify(Version);
        if (Encoding.GetByteCount(next) + Encoding.GetPreamble().Length > MaxBytes)
            throw new InvalidDataException(Loc.Get("Box.Large"));
        if (!string.Equals(Encoding.GetString(Encoding.GetBytes(next)), next, StringComparison.Ordinal))
            throw new InvalidDataException(Loc.Get("Box.Encoding"));
        var saved = revision = MdFileIo.WriteVersion(PathName, next, Encoding, Version);
        DataChanges.Record(AppPaths.DataDir);
        return () =>
        {
            Verify(saved);
            if (Version == "missing")
            {
                var undo = Folder("undo");
                Directory.CreateDirectory(undo);
                File.Move(PathName, Path.Combine(undo, Guid.NewGuid().ToString("N") + ".md.bak"));
            }
            else MdFileIo.WriteVersion(PathName, Text, Encoding, saved);
            DataChanges.Record(AppPaths.DataDir);
            return true;
        };
    }
}
