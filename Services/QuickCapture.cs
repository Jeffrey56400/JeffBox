using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TodoApp.Services;

internal static class QuickCapture
{
    public const int MaxLength = 64000;
    internal static string Root => Path.Combine(AppPaths.DataDir, "quick-notes");
    static string Draft => Path.Combine(Root, "capture.draft");
    static string DraftState => Draft + ".state";

    public static string EnsureFolder()
    {
        Directory.CreateDirectory(Root);
        if (FsWalk.IsLink(Root)) throw new IOException("Unsafe quick capture folder.");
        return Root;
    }

    public static (bool Note, string Text) ReadDraft() => ReadDraft(out _);

    internal static (bool Note, string Text) ReadDraft(out EntryChoice choice)
    {
        choice = EntryChoice.Auto;
        if (!File.Exists(Draft)) return (false, "");
        if (FsWalk.IsLink(Root) || FsWalk.IsLink(Draft) || new FileInfo(Draft).Length > MaxLength * 4 + 8)
            throw new IOException("Invalid capture draft.");
        string raw = File.ReadAllText(Draft, new UTF8Encoding(false, true));
        if (raw.Length < 2 || raw[0] is not ('N' or 'T') || raw[1] != '\n' || raw.Length > MaxLength + 2)
            throw new InvalidDataException("Invalid capture format.");
        if (raw[0] == 'T') choice = ReadChoice(raw);
        return (raw[0] == 'N', raw[2..]);
    }

    // Older builds read the original T/N file verbatim. A separate choice is valid for one exact draft only.
    static string ChoiceRecord(char flag, string raw) =>
        flag + "\n" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(flag + raw)));

    static EntryChoice ReadChoice(string raw)
    {
        try
        {
            if (!File.Exists(DraftState) || FsWalk.IsExistingLink(DraftState) ||
                new FileInfo(DraftState).Length != 66) return EntryChoice.Auto;
            string record = File.ReadAllText(DraftState);
            if (record.Length == 66 && record == ChoiceRecord(record[0], raw))
                return record[0] switch
                {
                    'R' => EntryChoice.Remind,
                    'S' => EntryChoice.Silent,
                    'L' => EntryChoice.Literal,
                    _ => EntryChoice.Auto
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("QuickCapture", "Cannot read optional schedule choice.", ex);
        }
        return EntryChoice.Auto;
    }

    public static void WriteDraft(bool note, string text, EntryChoice choice = EntryChoice.Auto)
    {
        EnsureFolder();
        if (FsWalk.IsExistingLink(Draft) || FsWalk.IsExistingLink(DraftState))
            throw new IOException("Unsafe draft.");
        if (text.Length > MaxLength) throw new InvalidDataException("Invalid draft size.");
        string raw = (note ? "N\n" : "T\n") + text;
        if (text.Length == 0) File.Delete(Draft);
        else AtomicFile.WriteAllText(Draft, raw);
        DataChanges.Record(AppPaths.DataDir);

        var flag = choice switch
        {
            EntryChoice.Remind => 'R',
            EntryChoice.Silent => 'S',
            EntryChoice.Literal => 'L',
            _ => '\0'
        };
        if (!note && text.Length != 0 && flag != '\0')
            AtomicFile.WriteAllText(DraftState, ChoiceRecord(flag, raw));
        else if (File.Exists(DraftState)) File.Delete(DraftState);
    }

    public static string SaveNote(string text)
    {
        string title = text.Trim().Split(['\r', '\n'], 2)[0].TrimStart('#', ' ', '\t');
        var illegal = Path.GetInvalidFileNameChars();
        var safe = new StringBuilder(48);
        foreach (var rune in title.EnumerateRunes())
        {
            if (safe.Length >= 42) break;
            if (rune.IsBmp && illegal.Contains((char)rune.Value)) safe.Append('_');
            else safe.Append(rune);
        }
        var name = $"{DateTime.Now:yyyyMMdd-HHmmss-fff} {safe.ToString().Trim()}-{Guid.NewGuid().ToString("N")[..6]}.md";
        var path = Path.Combine(EnsureFolder(), name);
        AtomicFile.WriteChecked(path, text, null, createOnly: true);
        DataChanges.Record(AppPaths.DataDir);
        var settings = AppSettings.Current;
        settings.RecentFiles.Insert(0, path);
        if (settings.RecentFiles.Count > 10) settings.RecentFiles.RemoveRange(10, settings.RecentFiles.Count - 10);
        LaunchHistory.RecordNote(settings, path);
        settings.Save();
        return path;
    }
}
