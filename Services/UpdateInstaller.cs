using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace TodoApp.Services;

internal static class UpdateInstaller
{
    internal static string Distribution => typeof(UpdateInstaller).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "JeffBoxDistribution")?.Value ?? "";

    internal static bool CanReplace => Distribution is "FrameworkDependent" or "SelfContained" or "SelfContainedFast";
    internal static bool Installed => IsInstalledCopy(AppContext.BaseDirectory, Distribution, AppPaths.IsPortable);

    internal static bool IsInstalledCopy(string directory, string distribution, bool portable) =>
        !portable && (distribution == "FrameworkDependent" ||
            distribution == "SelfContainedFast" && File.Exists(Path.Combine(directory, "JeffBox.installed"))) &&
        File.Exists(Path.Combine(directory, "unins000.exe"));

    internal static string AssetName(string version, string? distribution = null, bool? installed = null)
    {
        if (installed ?? Installed) return $"JeffBox-Setup-{version}.exe";
        return (distribution ?? Distribution) switch
        {
            "SelfContained" => "JeffBox-SelfContained.exe",
            "SelfContainedFast" => "JeffBox-SelfContainedFast.exe",
            _ => "JeffBox.exe"
        };
    }

    static void Verify(Stream input, ReleaseAsset asset)
    {
        if (asset.Size > 0 && input.Length != asset.Size ||
            !Convert.ToHexString(SHA256.HashData(input)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Downloaded update changed before installation.");
    }

    internal static PendingInstall Prepare(VerifiedUpdate update)
    {
        var current = Environment.ProcessPath;
        if (!CanReplace || current == null || AppPaths.IsSandbox ||
            !UpdateChecker.IsStableTag(update.Version) || update.Asset.Name != AssetName(update.Version))
            throw new InvalidOperationException("Use the verified download to update manually.");

        if (Installed)
        {
            using var exe = File.OpenRead(update.Path);
            Verify(exe, update.Asset);
            return new PendingInstall(null, update.Path, update, path =>
            {
                using var process = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    Arguments = "/SP- /NORESTART"
                }) ?? throw new InvalidOperationException("Installer did not start.");
            });
        }

        // No target comes from a feed, external process or command line.
        var psi = new ProcessStartInfo(current)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(current)!,
            Arguments = $"--wait-pid {Environment.ProcessId}"
        };
        return Stage(current, update, _ =>
        {
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Update did not start.");
        });
    }

    internal static PendingInstall Stage(string current, VerifiedUpdate update, Action<string> start)
    {
        if (!File.Exists(current) || FsWalk.IsLink(current)) throw new IOException("Invalid application path.");
        string staged = Path.Combine(Path.GetDirectoryName(current)!, $".JeffBox-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using var source = File.OpenRead(update.Path);
            using var output = new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            created = true;
            source.CopyTo(output);
            output.Flush(true);
            output.Position = 0;
            Verify(output, update.Asset);
            return new PendingInstall(current, staged, update, start);
        }
        catch
        {
            if (created) RemoveStaging(staged);
            throw;
        }
    }

    static void RemoveStaging(string path)
    {
        try { if (File.Exists(path) && !FsWalk.IsLink(path)) File.Delete(path); }
        catch (Exception ex) { AppLog.Warn("Update.Cleanup", "Staging cleanup failed.", ex); }
    }

    internal sealed class PendingInstall(string? current, string staged, VerifiedUpdate update, Action<string> start) : IDisposable
    {
        bool _finished;
        bool _ownsStaging = current != null;
        internal string Download => update.Path;

        // Call only after the windows and all application exit handlers have finished.
        // A running single-file app can still need its original bundle to load a dependency.
        internal string? Complete(int exitCode)
        {
            if (_finished) throw new InvalidOperationException("Update already completed or cancelled.");
            _finished = true;
            if (exitCode != 0) return null;
            if (FsWalk.IsExistingLink(staged)) throw new IOException("Invalid staging path.");
            if (current == null)
            {
                using var setup = File.OpenRead(staged);
                Verify(setup, update.Asset);
                start(staged);
                return null;
            }

            if (!File.Exists(current) || FsWalk.IsLink(current)) throw new IOException("Invalid application path.");
            using var source = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Verify(source, update.Asset);
            string previous = $"{current}.{Guid.NewGuid():N}.previous";
            File.Move(current, previous);
            try
            {
                File.Move(staged, current);
                _ownsStaging = false;
                using var check = File.OpenRead(current);
                Verify(check, update.Asset);
                start(current);
                return previous;
            }
            catch
            {
                if (!_ownsStaging)
                {
                    File.Move(current, staged);
                    _ownsStaging = true;
                }
                File.Move(previous, current);
                throw;
            }
        }

        public void Dispose()
        {
            _finished = true;
            if (!_ownsStaging) return;
            RemoveStaging(staged);
            _ownsStaging = false;
        }
    }
}
