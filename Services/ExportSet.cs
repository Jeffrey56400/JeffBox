using System.IO;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

// Publish a completed group with a same-volume directory rename. Only remove our own unmodified files.
internal sealed class ExportSet : IDisposable
{
    readonly string _destination;
    readonly string _stage;
    readonly List<(string Path, string Digest)> _files = [];
    readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    bool _published;

    internal ExportSet(string destination)
    {
        _destination = LocalPath(destination);
        LocalFiles.Validate(_destination);
        ExpectNew(_destination);
        var parent = Path.GetDirectoryName(_destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        _stage = Path.Combine(parent, ".jeffbox-" + Guid.NewGuid().ToString("N") + ".tmp");
        ExpectNew(_stage);
        Directory.CreateDirectory(_stage);
    }

    internal void Write(string name, byte[] bytes, string? group = null)
    {
        if (_published) throw new InvalidOperationException();
        string dir = _stage;
        if (group != null)
        {
            dir = Path.Combine(dir, Leaf(group));
            LocalFiles.Validate(dir);
            Directory.CreateDirectory(dir);
            _folders.Add(dir);
        }
        string path = Path.Combine(dir, Leaf(name));
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        Create(path, s => s.Write(bytes));
        _files.Add((path, digest));
    }

    internal void Publish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_published || _files.Count == 0) throw new InvalidOperationException();
        LocalFiles.Validate(_stage);
        LocalFiles.Validate(_destination);
        ExpectNew(_destination);
        Directory.Move(_stage, _destination);
        _published = true;
    }

    public void Dispose()
    {
        if (_published) return;
        foreach (var (path, digest) in _files)
        {
            try
            {
                LocalFiles.Validate(path);
                if (File.Exists(path) && MdFileIo.DiskDigest(path) == digest) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppLog.Warn("Tools.Export", "Could not remove temporary output.", ex); }
        }
        foreach (string folder in _folders.Append(_stage))
        {
            try
            {
                LocalFiles.Validate(folder);
                Directory.Delete(folder, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppLog.Warn("Tools.Export", "Temporary folder retained.", ex); }
        }
    }
}
