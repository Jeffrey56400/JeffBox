using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace TodoApp.Services;

// Keep a revision of small, app-owned documents. An old window may never
// replace a newer file, and malformed or linked files are never reset implicitly.
internal sealed class LocalRecord<T> where T : class, new()
{
    const int MaxBytes = 8 * 1024 * 1024;
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    readonly string _path;
    readonly JsonTypeInfo<T> _type;
    string? _revision;
    internal T Value { get; private set; }

    internal LocalRecord(string name, JsonTypeInfo<T> type)
    {
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Invalid record name.", nameof(name));
        _path = Path.Combine(AppPaths.DataDir, "journal", name + ".json");
        _type = type;
        _revision = Read();
        Value = _revision == null ? new T() : JsonSerializer.Deserialize(_revision, type)
            ?? throw new InvalidDataException("Missing content.");
    }

    string? Read()
    {
        if (FsWalk.IsExistingLink(Path.GetDirectoryName(_path)!) || FsWalk.IsExistingLink(_path))
            throw new IOException("Unsafe data path.");
        if (!File.Exists(_path)) return null;
        if (new FileInfo(_path).Length > MaxBytes) throw new InvalidDataException("Record is too large.");
        return File.ReadAllText(_path, Utf8);
    }

    internal void Verify()
    {
        if (_revision != Read()) throw new IOException("The stored data was edited elsewhere.");
    }

    internal void Save(T next)
    {
        var text = JsonSerializer.Serialize(next, _type);
        if (Utf8.GetByteCount(text) > MaxBytes) throw new InvalidDataException("Record is too large.");
        Verify();
        AtomicFile.WriteChecked(_path, text, Utf8, _ => Verify(), createOnly: _revision == null);
        _revision = text;
        Value = next;
        DataChanges.Record(AppPaths.DataDir);
    }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(List<FocusEntry>))]
[JsonSerializable(typeof(InboxBook))]
[JsonSerializable(typeof(List<DiskSnapshot>))]
[JsonSerializable(typeof(List<LayoutPreset>))]
[JsonSerializable(typeof(List<LifeItem>))]
[JsonSerializable(typeof(List<Bill>))]
[JsonSerializable(typeof(List<StudyCard>))]
[JsonSerializable(typeof(List<WebCut>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<StudioResult>))]
[JsonSerializable(typeof(List<ProjectScene>))]
[JsonSerializable(typeof(List<StudioRecipe>))]
[JsonSerializable(typeof(List<ProjectTemplate>))]
internal partial class JournalContext : JsonSerializerContext { }
