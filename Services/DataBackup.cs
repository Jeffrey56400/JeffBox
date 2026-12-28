using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace TodoApp.Services;

/// <summary>备份恢复预校验结果</summary>
public sealed record BackupValidationResult(bool IsValid, string? ErrorMessage = null, string? InvalidEntry = null);

/// <summary>
/// 导入失败且回滚不完整：部分原文件没能从隔离目录放回原位，隔离目录因此保留（删了它们就永久丢失）。
/// 消息里带隔离目录路径与滞留清单，供导入失败的弹窗告诉用户文件在哪里。
/// </summary>
public sealed class ImportRollbackIncompleteException : InvalidOperationException
{
    public string QuarantineRoot { get; }
    public IReadOnlyList<(string Original, string Quarantined)> Stranded { get; }

    public ImportRollbackIncompleteException(string quarantineRoot,
        IReadOnlyList<(string Original, string Quarantined)> stranded, Exception innerException)
        : base(BuildMessage(quarantineRoot, stranded), innerException)
    {
        QuarantineRoot = quarantineRoot;
        Stranded = stranded;
    }

    static string BuildMessage(string quarantineRoot, IReadOnlyList<(string Original, string Quarantined)> stranded) =>
        $"Import failed and rollback was incomplete: {stranded.Count} original file(s) could not be restored " +
        $"and are still kept in the quarantine directory {quarantineRoot}: " +
        string.Join("; ", stranded.Select(s => $"{s.Quarantined} -> {s.Original}"));
}

/// <summary>
/// 全量数据备份：把 %APPDATA%\JeffBox 打包成 zip（todos / tools / settings / attachments），
/// 导入时整目录覆盖并以重启生效。zip 用系统内置 System.IO.Compression，零外部依赖。
/// </summary>
public static partial class DataBackup
{
    const string PreimportPrefix = "JeffBox-preimport-";
    const string PreimportPattern = "JeffBox-preimport-*.zip";
    const int DefaultPreimportKeepCount = 3;
    public const string BackupsSubdirName = "backups";
    const string AutoBackupPrefix = "auto-";
    const string AutoBackupPattern = "auto-*.zip";
    public const int DefaultAutoBackupRetainCount = 7;
    static long _preimportSeq;

    // 解压上限：防 zip 炸弹（单条目 512 MB、总量 2 GB），校验阶段超限即拒绝导入
    const long MaxEntryBytes = 512L * 1024 * 1024;
    const long MaxTotalBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>测试用：覆盖解压上限（单条目 / 累计），null 表示用默认值</summary>
    internal static long? MaxEntryBytesOverride;
    internal static long? MaxTotalBytesOverride;

    /// <summary>测试用：覆盖临时根目录（隔离目录 / 安全副本 / 暂存回退目录），避免污染或误删宿主机共享 %TEMP%</summary>
    internal static string? TempRootOverride;
    internal static string TempRoot => TempRootOverride ?? Path.GetTempPath();

    /// <summary>自动滚动备份存放目录（&lt;DataDir&gt;\backups）</summary>
    public static string AutoBackupsDir => Path.Combine(AppPaths.DataDir, BackupsSubdirName);

    // 数据目录与暂存目录的枚举一律走 FsWalk（不跟随 junction/symlink；云同步占位符照常处理）：
    // 链接指向数据目录之外的真实文件，跟随枚举会把外面的文件误打包进备份、或在导入时误移走甚至永久删除。
    // 隐藏/系统文件照常导出、照常隔离；不可访问的子目录让枚举抛异常（与 SearchOption 重载的旧行为一致）。

    /// <summary>测试用：在移走一个多余文件之前调用。抛错时已移走的文件会放回，数据目录保持导入前原样（不会提交解压结果）。</summary>
    internal static Action<string>? OnRemovingExtra;

    /// <summary>测试用：在把一个暂存文件移入数据目录之前调用（参数为目标路径）。抛错时模拟提交阶段中途失败，已写入的文件会被回滚。</summary>
    internal static Action<string>? OnMovingStagedFile;

    /// <summary>测试用：在把一个隔离文件放回原路径之前调用（参数为原路径）。可在这里占住目标位置制造放回失败。</summary>
    internal static Action<string>? OnRestoringQuarantined;

    /// <summary>导入进行中标记文件的扩展名：写在数据目录之外，强杀后启动期据此提示</summary>
    const string ImportInProgressMarkerSuffix = ".import-inprogress";

    /// <summary>
    /// 本次导入前的安全副本（ExportToTemp 的产物）。导入中断标记里记下它的路径，
    /// 启动期提示用户可用「导入恢复」重新导入这份安全副本。
    /// </summary>
    internal static string? CurrentPreimportCopy { get; private set; }

    /// <summary>导入被中断（强杀 / 回滚不完整）后留下的线索，各路径来自数据目录之外的标记文件</summary>
    public sealed record InterruptedImportInfo(
        string DataDir, string? StagingRoot, string? QuarantineRoot, string? PreimportZip, string? StartedUtc);

    /// <summary>标记文件路径：&lt;数据目录父目录&gt;\&lt;数据目录名&gt;.import-inprogress（在数据目录之外、可由数据目录推出）</summary>
    internal static string GetImportInProgressMarkerPath(string dataDir)
    {
        var full = Path.GetFullPath(dataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full);
        // 数据目录直接位于卷根（没有父目录）时退回系统临时目录，保证标记始终写在数据目录之外
        return string.IsNullOrEmpty(parent)
            ? Path.Combine(TempRoot, Path.GetFileName(full) + ImportInProgressMarkerSuffix)
            : Path.Combine(parent, Path.GetFileName(full) + ImportInProgressMarkerSuffix);
    }

    /// <summary>
    /// 写导入进行中标记（纯文本 UTF-8，每行 键=值）。写在数据目录之外：crash.log 随即会被移进隔离目录，
    /// 留痕不能只靠它。标记写不进去不挡住导入，只记日志。
    /// </summary>
    static void WriteImportInProgressMarker(string markerPath, InterruptedImportInfo info)
    {
        try
        {
            File.WriteAllText(markerPath,
                $"dataDir={info.DataDir}\n" +
                $"stagingRoot={info.StagingRoot}\n" +
                $"quarantineRoot={info.QuarantineRoot}\n" +
                $"preimportZip={info.PreimportZip}\n" +
                $"startedUtc={info.StartedUtc}\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.Restore", $"Failed writing import-in-progress marker {markerPath}", ex);
        }
    }

    static void DeleteImportInProgressMarker(string markerPath)
    {
        try
        {
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.Restore", $"Failed deleting import-in-progress marker {markerPath}", ex);
        }
    }

    /// <summary>
    /// 启动期检测：读取并解析当前数据目录的导入进行中标记（基于 AppPaths.DataDir）。
    /// 标记存在说明上次导入被强杀或回滚有滞留；用 Error 级别把全部路径写进日志，返回记录供界面提示。
    /// </summary>
    public static InterruptedImportInfo? FindInterruptedImport() => ReadInterruptedImport(AppPaths.DataDir);

    internal static InterruptedImportInfo? ReadInterruptedImport(string dataDir)
    {
        var markerPath = GetImportInProgressMarkerPath(dataDir);
        if (!File.Exists(markerPath)) return null;
        try
        {
            string? dataDirValue = null, staging = null, quarantine = null, preimport = null, started = null;
            foreach (var line in File.ReadAllLines(markerPath))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var value = line[(eq + 1)..];
                switch (line[..eq])
                {
                    case "dataDir": dataDirValue = value; break;
                    case "stagingRoot": staging = value; break;
                    case "quarantineRoot": quarantine = value; break;
                    case "preimportZip": preimport = value; break;
                    case "startedUtc": started = value; break;
                }
            }
            var info = new InterruptedImportInfo(dataDirValue ?? dataDir,
                NullIfEmpty(staging), NullIfEmpty(quarantine), NullIfEmpty(preimport), NullIfEmpty(started));
            AppLog.Error("DataBackup.InterruptedImport", DescribeInterruptedImport(info));
            return info;
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.InterruptedImport", $"Failed reading import-in-progress marker {markerPath}", ex);
            return null;
        }

        static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    static string DescribeInterruptedImport(InterruptedImportInfo info) =>
        $"Last backup import did not complete. Data dir: {info.DataDir}; staging: {info.StagingRoot ?? "-"} " +
        $"quarantine (original files from before the import, keep it): {info.QuarantineRoot ?? "-"} " +
        $"pre-import safety copy: {info.PreimportZip ?? "-"}; started (UTC): {info.StartedUtc ?? "-"}";

    /// <summary>启动期提示文案：列出各路径，并提示可用「导入恢复」重新导入安全副本。</summary>
    internal static string BuildInterruptedImportPrompt(InterruptedImportInfo info)
    {
        var startedLocal = DateTime.TryParse(info.StartedUtc, null, DateTimeStyles.RoundtripKind, out var startedUtc)
            ? startedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "-";
        return Loc.F("Backup.ImportInterruptedMsg",
            info.DataDir, info.StagingRoot ?? "-", info.QuarantineRoot ?? "-", info.PreimportZip ?? "-", startedLocal);
    }

    /// <summary>
    /// 用户确认后：删除标记文件与暂存目录（它只是用户手里那个 zip 的一次解压，可以放心删）；
    /// 保留隔离目录与导入前安全副本（它们可能是原数据的唯一一份）。
    /// </summary>
    internal static void ResolveInterruptedImport(InterruptedImportInfo info)
    {
        DeleteImportInProgressMarker(GetImportInProgressMarkerPath(info.DataDir));
        // 只删形如 jb-staging-* 的目录：标记文件可被篡改，不能按任意路径递归删除
        if (info.StagingRoot is { } staging &&
            Path.GetFileName(staging).StartsWith("jb-staging-", StringComparison.Ordinal))
            TryDeleteDirectory(staging);
    }

    /// <summary>把数据目录打包到 zipPath（已存在则原子覆盖；拒绝导出到 DataDir 内部）</summary>
    public static void Export(string zipPath)
    {
        lock (ArchiveLock) ExportCore(zipPath, false, "manual");
    }

    static void ExportCore(string zipPath, bool allowAutoBackupsDir, string kind)
    {
        long generation = DataChanges.Generation;
        if (kind != "raw" && (TodoStorage.HasPendingChanges || LauncherStorage.HasPendingChanges))
            throw new IOException("Pending changes have not been saved.");
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);

        var dir = AppPaths.DataDir;
        var dirFull = Path.GetFullPath(dir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dirPrefix = dirFull + Path.DirectorySeparatorChar;
        var backupsPrefix = Path.Combine(dirFull, BackupsSubdirName) + Path.DirectorySeparatorChar;
        var zipFull = Path.GetFullPath(zipPath);

        var insideDataDir = string.Equals(zipFull, dirFull, StringComparison.OrdinalIgnoreCase) ||
                            zipFull.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase);
        if (insideDataDir && !(allowAutoBackupsDir && zipFull.StartsWith(backupsPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Export path cannot be inside the JeffBox data directory.");
        }

        var parent = Path.GetDirectoryName(zipFull);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var tmpZip = Path.Combine(parent ?? TempRoot, $".{Path.GetFileName(zipFull)}.{Guid.NewGuid():N}.tmp");
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                WriteArchive(dir, tmpZip, kind, generation);
                if (kind == "raw") break;
                var result = ValidateBackup(tmpZip);
                if (!result.IsValid) throw new InvalidDataException(result.ErrorMessage);
                if (TodoStorage.HasPendingChanges || LauncherStorage.HasPendingChanges)
                    throw new IOException("Changes still pending. Retry the backup.");
                if (generation == DataChanges.Generation) break;
                if (attempt >= 1) throw new IOException("Data changed while archiving. Retry the backup.");
                File.Delete(tmpZip);
                generation = DataChanges.Generation;
            }
            File.Move(tmpZip, zipFull, overwrite: kind != "auto");
        }
        catch
        {
            try
            {
                if (File.Exists(tmpZip)) File.Delete(tmpZip);
            }
            catch (Exception cleanupEx)
            {
                AppLog.Warn("DataBackup.Export", $"Failed deleting temp archive {tmpZip}", cleanupEx);
            }
            throw;
        }
    }

    internal static bool ShouldExcludeFromExport(string filePath) =>
        ShouldExcludeFromExport(filePath, AppPaths.DataDir);

    internal static bool ShouldExcludeFromExport(string filePath, string? dataDir)
    {
        var name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(name)) return true;
        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains(".corrupt-", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("crash.log", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(name, "open_request.txt", StringComparison.OrdinalIgnoreCase)) return true;

        var normSlash = filePath.Replace('\\', '/').TrimStart('/');
        if (normSlash.StartsWith(BackupsSubdirName + "/", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(dataDir) && Path.IsPathRooted(filePath))
        {
            try
            {
                var root = Path.GetFullPath(dataDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var backupsPrefix = Path.Combine(root, BackupsSubdirName) + Path.DirectorySeparatorChar;
                var full = Path.GetFullPath(filePath);
                if (full.StartsWith(backupsPrefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
        }

        return false;
    }

    /// <summary>
    /// 静默每日滚动自动备份：每日最多在 &lt;DataDir&gt;\backups\ 下创建一份 auto-yyyyMMdd.zip，
    /// 仅当存在核心用户数据（todos.json 或 tools.json）且自最新一份自动备份以来用户数据文件发生修改时执行，
    /// 并自动清理超出 retainCount 的旧 auto-*.zip。
    /// </summary>
    public static bool TryCreateDailyAutoBackup(int retainCount = DefaultAutoBackupRetainCount) =>
        TryCreateDailyAutoBackup(retainCount, DateTime.Now, out _);

    internal static bool TryCreateDailyAutoBackup(int retainCount, DateTime nowLocal, out string? createdZipPath)
    {
        lock (ArchiveLock)
            return CreateDailyBackup(retainCount, nowLocal, out createdZipPath);
    }

    static bool CreateDailyBackup(int retainCount, DateTime nowLocal, out string? createdZipPath)
    {
        createdZipPath = null;
        try
        {
            if (TodoStorage.HasPendingChanges || LauncherStorage.HasPendingChanges ||
                TodoStorage.LastLoadFailed || AppSettings.LastLoadFailed || LauncherStorage.LastLoadFailed ||
                TodoStorage.SuppressSaveForRestore || AppSettings.SuppressSaveForRestore || LauncherStorage.SuppressSaveForRestore)
                return false;

            var dir = AppPaths.DataDir;
            if (!Directory.Exists(dir))
                return false;

            var hasCoreData = false;
            var latestDataWriteUtc = DateTime.MinValue;
            foreach (var file in FsWalk.EnumerateFiles(dir))
            {
                if (ShouldExcludeFromExport(file, dir))
                    continue;

                var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                if (rel.Equals("todos.json", StringComparison.OrdinalIgnoreCase) ||
                    rel.Equals("tools.json", StringComparison.OrdinalIgnoreCase) ||
                    rel.Equals("md-drafts/draft.json", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("journal/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("quick-notes/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("saved-drafts/", StringComparison.OrdinalIgnoreCase))
                {
                    hasCoreData = true;
                }

                var writeUtc = File.GetLastWriteTimeUtc(file);
                if (writeUtc > latestDataWriteUtc)
                    latestDataWriteUtc = writeUtc;
            }

            if (!hasCoreData)
                return false;

            var backupsDir = Path.Combine(dir, BackupsSubdirName);
            if (FsWalk.IsExistingLink(backupsDir)) return false;
            var todayZip = Path.Combine(backupsDir, $"{AutoBackupPrefix}{nowLocal.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.zip");
            if (File.Exists(todayZip))
            {
                CleanupOldAutoBackups(backupsDir, retainCount);
                return false;
            }

            if (Directory.Exists(backupsDir))
            {
                var latestExisting = OrderAutoBackupFiles(new DirectoryInfo(backupsDir).EnumerateFiles(AutoBackupPattern))
                    .FirstOrDefault();
                if (latestExisting != null && latestDataWriteUtc <= latestExisting.LastWriteTimeUtc)
                {
                    CleanupOldAutoBackups(backupsDir, retainCount);
                    return false;
                }
            }

            ExportCore(todayZip, true, "auto");
            if (File.GetLastWriteTimeUtc(todayZip) < latestDataWriteUtc)
                File.SetLastWriteTimeUtc(todayZip, latestDataWriteUtc);

            CleanupOldAutoBackups(backupsDir, retainCount);
            createdZipPath = todayZip;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.AutoBackup", "Silent daily auto-backup failed", ex);
            return false;
        }
    }

    /// <summary>按日期由新到旧列出当前数据目录下的全部自动快照路径</summary>
    public static IReadOnlyList<string> ListAutoBackups()
    {
        try
        {
            var backupsDir = AutoBackupsDir;
            if (!Directory.Exists(backupsDir))
                return Array.Empty<string>();
            return OrderAutoBackupFiles(new DirectoryInfo(backupsDir).EnumerateFiles(AutoBackupPattern))
                .Select(f => f.FullName)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.AutoBackup", "Failed enumerating auto-backups", ex);
            return Array.Empty<string>();
        }
    }

    internal static void CleanupOldAutoBackups(string backupsDir, int retainCount)
    {
        try
        {
            if (!Directory.Exists(backupsDir) || FsWalk.IsExistingLink(backupsDir)) return;
            var keep = Math.Max(0, retainCount);
            var toDelete = OrderAutoBackupFiles(new DirectoryInfo(backupsDir).EnumerateFiles(AutoBackupPattern))
                .Skip(keep)
                .ToList();
            foreach (var f in toDelete)
            {
                try { if (IsOwned(f, "auto")) f.Delete(); }
                catch (Exception ex)
                {
                    AppLog.Warn("DataBackup.AutoBackup", $"Failed pruning old auto-backup {f.FullName}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.AutoBackup", "Failed cleaning old auto-backups", ex);
        }
    }

    static IEnumerable<FileInfo> OrderAutoBackupFiles(IEnumerable<FileInfo> files) =>
        files.Where(f => TryParseAutoBackupDateKey(f.Name) != 0 && !FsWalk.IsLink(f.FullName))
             .OrderByDescending(f => TryParseAutoBackupDateKey(f.Name))
             .ThenByDescending(f => f.LastWriteTimeUtc)
             .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase);

    static int TryParseAutoBackupDateKey(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.StartsWith(AutoBackupPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var datePart = stem[AutoBackupPrefix.Length..];
            if (DateTime.TryParseExact(datePart, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
                int.TryParse(datePart, NumberStyles.None, CultureInfo.InvariantCulture, out var ymd))
                return ymd;
        }
        return 0;
    }

    /// <summary>导出到临时目录（导入前对当前数据的安全副本，并自动清理仅保留最近 3 份）</summary>
    public static string ExportToTemp() =>
        ExportToTemp(TempRoot, DefaultPreimportKeepCount);

    internal static string ExportToTemp(string targetDir, int keepCount = DefaultPreimportKeepCount, string? preserve = null)
    {
        lock (ArchiveLock) return CreateSafetyArchive(targetDir, keepCount, preserve);
    }

    static string CreateSafetyArchive(string targetDir, int keepCount, string? preserve)
    {
        Directory.CreateDirectory(targetDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var seq = Interlocked.Increment(ref _preimportSeq);
        var path = Path.Combine(targetDir, $"{PreimportPrefix}{stamp}-{seq}.zip");
        while (File.Exists(path))
        {
            seq = Interlocked.Increment(ref _preimportSeq);
            path = Path.Combine(targetDir, $"{PreimportPrefix}{stamp}-{seq}.zip");
        }

        ExportCore(path, false, "safety");
        CurrentPreimportCopy = path; // 导入中断标记里要记下这份安全副本的位置
        CleanupOldPreimports(targetDir, keepCount, preserve, path);
        return path;
    }

    /// <summary>清理旧的 JeffBox-preimport-*.zip，按修改时间倒序保留最近 keepCount 个</summary>
    public static void CleanupOldPreimports(int keepCount = DefaultPreimportKeepCount) =>
        CleanupOldPreimports(TempRoot, keepCount);

    internal static void CleanupOldPreimports(string targetDir, int keepCount, string? preserve = null, string? fresh = null)
    {
        try
        {
            if (!Directory.Exists(targetDir)) return;
            var keep = Math.Max(0, keepCount);
            var files = new DirectoryInfo(targetDir)
                .EnumerateFiles(PreimportPattern)
                .Where(f => IsOwned(f, "safety"))
                .OrderByDescending(f => string.Equals(f.FullName, fresh, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => string.Equals(f.FullName, preserve, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Skip(keep)
                .ToList();

            foreach (var f in files)
            {
                try
                {
                    if (!string.Equals(f.FullName, preserve, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(f.FullName, fresh, StringComparison.OrdinalIgnoreCase))
                        f.Delete();
                }
                catch (Exception ex)
                {
                    AppLog.Warn("DataBackup.CleanupPreimports", $"Failed deleting old preimport {f.FullName}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.CleanupPreimports", "Failed enumerating preimport backups", ex);
        }
    }

    /// <summary>全面预校验备份 zip：结构合法、无路径穿越、必含 todos.json 或 tools.json 且包内 JSON 均可解析</summary>
    public static BackupValidationResult ValidateBackup(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return new BackupValidationResult(false, "Backup file does not exist.");

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var hasCoreFile = false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var totalEntryBytes = 0L;
            var maxEntry = MaxEntryBytesOverride ?? MaxEntryBytes;
            var maxTotal = MaxTotalBytesOverride ?? MaxTotalBytes;
            var probeRoot = Path.GetFullPath(Path.Combine(TempRoot, "jb-zip-probe"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            foreach (var entry in zip.Entries)
            {
                var raw = entry.FullName.Replace('\\', '/');
                if (string.IsNullOrEmpty(raw)) continue;

                // 防 Zip Slip：拒绝绝对路径或越界相对路径
                if (raw.StartsWith("/") || Path.IsPathRooted(raw))
                    return new BackupValidationResult(false, $"Unsafe archive entry path: {entry.FullName}", entry.FullName);

                var resolved = Path.GetFullPath(Path.Combine(probeRoot, raw));
                if (!resolved.StartsWith(probeRoot, StringComparison.OrdinalIgnoreCase))
                    return new BackupValidationResult(false, $"Unsafe archive entry traversal: {entry.FullName}", entry.FullName);

                // 统一条目名口径：拒绝归一化后与字面不一致的条目（首尾空白、空路径段、
                // 段以点或空白结尾、中间上级目录段）。Windows 落盘会剥掉尾随的点和空白，
                // 不拒绝的话「校验看到的路径」与「keep/解压落盘的路径」会不一致，可绕过核心文件校验与保护。
                var nameError = GetUnsafeEntryNameError(raw);
                if (nameError != null)
                    return new BackupValidationResult(false, nameError, entry.FullName);

                // 解压上限：按中央目录声明的长度先拒一轮（防 zip 炸弹撑爆内存/磁盘）；
                // 声明长度可被伪造，解压阶段还会按实际解出的字节数再执行一次
                if (!raw.EndsWith('/') && entry.Length > 0)
                {
                    if (entry.Length > maxEntry)
                        return new BackupValidationResult(false,
                            $"Archive entry exceeds size limit ({maxEntry / (1024 * 1024)} MB): {entry.FullName}",
                            entry.FullName);
                    totalEntryBytes += entry.Length;
                    if (totalEntryBytes > maxTotal)
                        return new BackupValidationResult(false,
                            $"Backup archive exceeds total size limit ({maxTotal / (1024 * 1024 * 1024)} GB).");
                }

                // 目录条目跳过内容检查
                if (raw.EndsWith("/")) continue;

                // 与保留集合/保护判定同口径的归一化结果（含反斜杠转斜杠、去首尾空白与斜杠）
                var norm = NormalizeArchivePath(entry.FullName);

                if (!seen.Add(norm))
                    return new(false, "Duplicate archive entry.", norm);
                if (norm.Equals("md-drafts/draft.json", StringComparison.OrdinalIgnoreCase))
                {
                    if (JsonSerializer.Deserialize(ReadEntryText(entry), MdDraftJsonContext.Default.MdDraftData) == null)
                        return new(false, "Invalid draft.", norm);
                }
                // Validate only application-owned JSON below the root.
                if (norm.Contains('/')) continue;

                if (norm.Equals("todos.json", StringComparison.OrdinalIgnoreCase))
                {
                    hasCoreFile = true;
                    var err = ValidateTodosEntry(entry);
                    if (err != null) return new BackupValidationResult(false, err, entry.FullName);
                }
                else if (norm.Equals("tools.json", StringComparison.OrdinalIgnoreCase))
                {
                    hasCoreFile = true;
                    var err = ValidateToolsEntry(entry);
                    if (err != null) return new BackupValidationResult(false, err, entry.FullName);
                }
                else if (norm.Equals("settings.json", StringComparison.OrdinalIgnoreCase))
                {
                    var err = ValidateSettingsEntry(entry);
                    if (err != null) return new BackupValidationResult(false, err, entry.FullName);
                }
                else if (norm.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var err = ValidateGenericJsonEntry(entry);
                    if (err != null) return new BackupValidationResult(false, err, entry.FullName);
                }
            }

            var manifest = ReadManifest(zip);
            if (manifest != null)
            {
                if (manifest.Kind == "raw" || !VerifyManifest(zip, manifest))
                    return new(false, "Backup contents do not match the manifest.");
                if (!hasCoreFile && !seen.Contains("settings.json") && !seen.Contains("md-drafts/draft.json") &&
                    !seen.Any(k => k.StartsWith("saved-drafts/", StringComparison.OrdinalIgnoreCase) ||
                        k.StartsWith("journal/", StringComparison.OrdinalIgnoreCase) ||
                        k.StartsWith("quick-notes/", StringComparison.OrdinalIgnoreCase)))
                    return new(false, "No restorable data.");
            }
            else if (!hasCoreFile)
                return new BackupValidationResult(false, "Backup archive contains neither todos.json nor tools.json.");

            return new BackupValidationResult(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("DataBackup.ValidateBackup", $"Invalid backup archive: {zipPath}", ex);
            return new BackupValidationResult(false, $"Cannot read backup archive: {ex.Message}");
        }
        catch (Exception ex)
        {
            AppLog.Error("DataBackup.ValidateBackup", ex, $"Unexpected error validating {zipPath}");
            return new BackupValidationResult(false, ex.Message);
        }
    }

    /// <summary>
    /// 条目名统一口径检查：字面名必须与归一化结果语义一致。
    /// 首尾空白、空路径段、以点或空白结尾的段、中间上级目录段都会让「校验时看到的路径」
    /// 与「解压实际落盘的路径」不一致（Windows 会剥掉尾随的点和空白），返回错误信息；合法时返回 null。
    /// </summary>
    static string? GetUnsafeEntryNameError(string raw)
    {
        // 目录条目允许以单个斜杠结尾，先去掉再分段检查
        var probe = raw.EndsWith('/') ? raw[..^1] : raw;
        if (probe.Length == 0) return null;

        if (probe != probe.Trim())
            return $"Unsafe archive entry name (leading/trailing whitespace): {raw}";

        foreach (var seg in probe.Split('/'))
        {
            if (seg.Length == 0)
                return $"Unsafe archive entry name (empty path segment): {raw}";
            if (seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return $"Invalid archive component: {raw}";
            if (seg == "..")
                return $"Unsafe archive entry name (parent directory segment): {raw}";
            if (seg != seg.Trim() || seg.EndsWith('.'))
                return $"Unsafe archive entry name (segment ends with dot or whitespace): {raw}";
        }
        return null;
    }

    static string ReadEntryText(ZipArchiveEntry entry)
    {
        // 读取条目文本前先按单条目上限做防御性检查（正常流程已在 ValidateBackup 阶段拒绝）
        var maxEntry = MaxEntryBytesOverride ?? MaxEntryBytes;
        if (entry.Length > maxEntry)
            throw new InvalidDataException(
                $"Archive entry exceeds size limit ({maxEntry / (1024 * 1024)} MB): {entry.FullName}");
        using var s = entry.Open();
        using var bytes = new MemoryStream();
        CopyAndHash(s, bytes, entry.Length);
        bytes.Position = 0;
        using var sr = new StreamReader(bytes, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd();
    }

    static string? ValidateTodosEntry(ZipArchiveEntry entry)
    {
        try
        {
            var json = ReadEntryText(entry);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return "todos.json root must be a JSON array.";
            var list = JsonSerializer.Deserialize(json, TodoJsonContext.Default.ListTodoItem);
            if (list == null)
                return "todos.json deserialized to null.";
            return null;
        }
        catch (Exception ex)
        {
            return $"Invalid todos.json: {ex.Message}";
        }
    }

    static string? ValidateToolsEntry(ZipArchiveEntry entry)
    {
        try
        {
            var json = ReadEntryText(entry);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.ListLaunchItem);
                if (list == null)
                    return "tools.json deserialized to null.";
                return null;
            }
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var data = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.LauncherData);
                if (data == null)
                    return "tools.json deserialized to null.";
                return null;
            }
            return "tools.json root must be a JSON object or array.";
        }
        catch (Exception ex)
        {
            return $"Invalid tools.json: {ex.Message}";
        }
    }

    static string? ValidateSettingsEntry(ZipArchiveEntry entry)
    {
        try
        {
            var json = ReadEntryText(entry);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return "settings.json root must be a JSON object.";
            var settings = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings);
            if (settings == null)
                return "settings.json deserialized to null.";
            return null;
        }
        catch (Exception ex)
        {
            return $"Invalid settings.json: {ex.Message}";
        }
    }

    static string? ValidateGenericJsonEntry(ZipArchiveEntry entry)
    {
        try
        {
            var json = ReadEntryText(entry);
            using var _ = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            return null;
        }
        catch (Exception ex)
        {
            return $"Invalid JSON in {entry.FullName}: {ex.Message}";
        }
    }

    /// <summary>是否像本应用导出的有效备份（根层有 todos.json 或 tools.json 且 JSON 合法可解析）</summary>
    public static bool LooksLikeBackup(string zipPath) =>
        ValidateBackup(zipPath).IsValid;

    /// <summary>
    /// 预校验通过后解压整包覆盖数据目录（导入即回滚到备份时刻；随后由调用方重启应用）。
    /// 两阶段提交：先整体解压到暂存目录，成功后才触碰数据目录，任何一步失败都可完整回滚到导入前。
    /// </summary>
    public static void Restore(string zipPath)
    {
        lock (ArchiveLock) RestoreCore(zipPath);
    }

    static void RestoreCore(string zipPath)
    {
        using var sourceGuard = File.OpenRead(zipPath);
        var check = ValidateBackup(zipPath);
        if (!check.IsValid)
        {
            AppLog.Warn("DataBackup.Restore", $"Rejected invalid backup {zipPath}: {check.ErrorMessage}");
            throw new InvalidDataException(check.ErrorMessage ?? "Invalid backup file.");
        }

        // 防止待决防抖写盘在解压后覆写恢复出来的 todos.json 与 tools.json
        // （不依赖调用点各自取消，任何新调用点也不会漏掉）
        TodoStorage.CancelPendingSave();
        LauncherStorage.CancelPendingSave();

        var dir = AppPaths.DataDir;
        Directory.CreateDirectory(dir);

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                var rel = NormalizeArchivePath(entry.FullName);
                if (rel.Length == 0 || entry.Name.Length == 0 || IsManifest(rel)) continue;
                if (rel.Contains("../", StringComparison.Ordinal) || Path.IsPathRooted(rel))
                    continue;
                keep.Add(rel);
            }
        }

        // 整目录回滚，但跳过源 zip，并保留包里没有对应核心文件的那一份本地数据。
        // 多余文件先移到临时目录，失败时放回，避免解压没发生却已经删掉用户文件。
        try
        {
            RemoveEntriesMissingFromBackup(dir, keep, Path.GetFullPath(zipPath));
        }
        finally
        {
            CurrentPreimportCopy = null; // 安全副本的位置只在本次导入期间有意义，不留给下一次
        }
    }

    static string NormalizeArchivePath(string fullName)
    {
        var norm = fullName.Replace('\\', '/').Trim();
        while (norm.StartsWith("./", StringComparison.Ordinal))
            norm = norm[2..];
        return norm.Trim('/');
    }

    /// <summary>
    /// 包里没有某一份核心文件时，不删除本地对应数据。
    /// 只有启动器的包因此不会清掉待办、设置和附件。
    /// </summary>
    static bool IsProtectedCoreFile(string relativePath, HashSet<string> keepRelative)
    {
        if (!keepRelative.Contains("todos.json") &&
            (relativePath.Equals("todos.json", StringComparison.OrdinalIgnoreCase) ||
             relativePath.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase) ||
             relativePath.StartsWith("trash/", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (!keepRelative.Contains("tools.json") &&
            relativePath.Equals("tools.json", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!keepRelative.Contains("settings.json") &&
            relativePath.Equals("settings.json", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!keepRelative.Contains(relativePath) &&
            relativePath.StartsWith(BackupsSubdirName + "/", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    /// <summary>
    /// 两阶段提交覆盖数据目录，使导入回到备份当时的内容：
    /// 先整包解压到暂存目录（失败时数据目录未被触碰），再把将被覆盖/多余的本地文件移入隔离目录，
    /// 最后把暂存内容移入数据目录；之后的任何一步失败都先删掉本次新写入、再按原路径放回隔离文件。
    /// 数据目录内的源 zip 永不移动，包里没有对应核心文件的本地数据原地保留。
    /// </summary>
    static void RemoveEntriesMissingFromBackup(string dataDir, HashSet<string> keepRelative, string preserveFullPath)
    {
        var root = Path.GetFullPath(dataDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var preserve = Path.GetFullPath(preserveFullPath);

        // 第一步：整包解压到与数据目录同卷的暂存目录。
        // 解压中途失败（损坏条目、磁盘满等）时数据目录完全未被触碰，删掉暂存目录后原样抛出。
        var stagingRoot = CreateStagingRoot(dataDir);
        try
        {
            ExtractToStaging(preserve, stagingRoot);
        }
        catch
        {
            TryDeleteDirectory(stagingRoot);
            throw;
        }

        var quarantineRoot = Path.Combine(TempRoot, "jb-restore-" + Guid.NewGuid().ToString("N"));
        // 留痕：进程在导入窗口被强杀时，可从日志里的隔离目录找回被移走的原文件。
        // crash.log 自己随后也会被移进隔离目录，所以线索另写进数据目录之外的标记文件（启动期据此提示）
        AppLog.Warn("DataBackup.Restore", $"Import quarantine directory (rollback files): {quarantineRoot}");
        // 标记在整包解压成功之后、数据目录里任何文件被移动之前写入；导入以一致状态结束时删除，
        // 回滚有滞留或进程被强杀时保留
        var markerPath = GetImportInProgressMarkerPath(dataDir);
        WriteImportInProgressMarker(markerPath, new InterruptedImportInfo(
            dataDir, stagingRoot, quarantineRoot, CurrentPreimportCopy, DateTime.UtcNow.ToString("O")));
        var moved = new List<(string Original, string Quarantined)>();
        var written = new List<string>();
        var createdDirs = new List<string>();
        var committed = false;
        try
        {
            var files = FsWalk.EnumerateFiles(dataDir).ToList();
            foreach (var file in files)
            {
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(full, preserve, StringComparison.OrdinalIgnoreCase))
                    continue;
                var rel = full[root.Length..].Replace('\\', '/');
                // 只有「受保护且包里没有这个文件」才原地保留；包里有的、会被覆盖的文件一律先移入隔离，
                // 这样回滚能放回（原地覆盖后回滚会把它当新写入删掉），成功时以包里的版本为准
                if (IsProtectedCoreFile(rel, keepRelative) && !keepRelative.Contains(rel))
                    continue; // 包里缺这份核心文件：本地数据原地保留，绝不移动

                // 多余文件与将被暂存文件覆盖的本地文件统一先移入隔离目录记录原路径，
                // 这样之后的任何一步失败都能把数据目录完整还原回导入前。
                if (!keepRelative.Contains(rel))
                    OnRemovingExtra?.Invoke(full); // 测试钩子只对多余文件触发
                var quarantined = Path.Combine(quarantineRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(quarantined)!);
                File.Move(full, quarantined);
                moved.Add((full, quarantined));
            }

            var dirs = FsWalk.EnumerateDirectories(dataDir)
                .OrderByDescending(d => d.Length)
                .ToList();
            foreach (var sub in dirs)
            {
                // 空目录删除失败（如被资源管理器等进程占用）只跳过并记日志：
                // 不影响导入正确性（解压会按需重建目录），不再触发整个导入的全量回滚
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(sub).Any())
                        Directory.Delete(sub);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("DataBackup.Restore", $"Failed deleting empty directory {sub}", ex);
                }
            }

            // 提交：把暂存目录内容整体移入数据目录，并记录新写入清单与新建目录以便失败回滚
            MoveStagingIntoDataDir(stagingRoot, dataDir, written, createdDirs);
            committed = true;
        }
        catch (Exception ex)
        {
            // 回滚：先删本次新写入的文件，再把隔离目录里的文件按原路径逐项放回（单项失败不阻断其余回滚）。
            // 回滚期间的日志先攒着、放回全部结束后再写：crash.log 自己也在被隔离/放回之列，途中写的日志会被放回来的旧文件覆盖掉。
            var deferredLogs = new List<Action>();
            RollbackWrittenFiles(written, deferredLogs);
            var stranded = RestoreQuarantine(moved, deferredLogs);
            // 提交阶段新建的目录在文件回滚后会留成空目录：按由深到浅的顺序删掉（放回后仍有内容的保留）
            RemoveDirectoriesCreatedDuringCommit(createdDirs, deferredLogs);
            TryDeleteDirectory(stagingRoot);
            foreach (var write in deferredLogs) write();

            if (stranded.Count > 0)
            {
                // 有原文件没能放回：隔离目录绝不删（删了它们就永久丢失），记 Error 留痕，
                // 并把隔离目录路径与滞留清单带进异常消息，由导入失败的弹窗告诉用户文件在哪里
                AppLog.Error("DataBackup.Restore",
                    $"Import rolled back with {stranded.Count} original file(s) still in quarantine directory {quarantineRoot}: " +
                    string.Join("; ", stranded.Select(s => $"{s.Quarantined} -> {s.Original}")));
                throw new ImportRollbackIncompleteException(quarantineRoot, stranded, ex);
            }

            TryDeleteDirectory(quarantineRoot);
            DeleteImportInProgressMarker(markerPath); // 全部放回：数据目录回到导入前的一致状态
            throw;
        }

        if (committed)
        {
            TryDeleteDirectory(quarantineRoot);
            TryDeleteDirectory(stagingRoot);
            DeleteImportInProgressMarker(markerPath);
        }
    }

    // Keep length and CRC checks independent of the runtime's ZIP stream truncation behavior.
    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint value = (uint)i;
        for (int bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) == 1 ? 0xEDB88320u : 0);
        return value;
    }).ToArray();

    static void ExtractToStaging(string zipPath, string stagingRoot)
    {
        var rootPrefix = Path.GetFullPath(stagingRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var maxEntry = MaxEntryBytesOverride ?? MaxEntryBytes;
        var maxTotal = MaxTotalBytesOverride ?? MaxTotalBytes;
        using var zip = ZipFile.OpenRead(zipPath);
        long total = 0;
        var buffer = new byte[64 * 1024];
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName) || IsManifest(entry.FullName)) continue;
            if (Path.IsPathRooted(entry.FullName))
                throw new InvalidDataException($"Unsafe archive entry path: {entry.FullName}");
            var dest = Path.GetFullPath(Path.Combine(stagingRoot, entry.FullName));
            if (!dest.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe archive entry traversal: {entry.FullName}");

            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(dest); // 目录条目（含 zip 里的空目录）
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var src = entry.Open();
            using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            long entryBytes = 0;
            uint crc = uint.MaxValue;
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                entryBytes += read;
                total += read;
                if (entryBytes > maxEntry)
                    throw new InvalidDataException(
                        $"Archive entry exceeds size limit ({maxEntry / (1024 * 1024)} MB): {entry.FullName}");
                if (total > maxTotal)
                    throw new InvalidDataException(
                        $"Backup archive exceeds total size limit ({maxTotal / (1024 * 1024 * 1024)} GB).");
                for (int i = 0; i < read; i++)
                    crc = (crc >> 8) ^ CrcTable[(byte)(crc ^ buffer[i])];
                dst.Write(buffer, 0, read);
            }
            if (entryBytes != entry.Length || ~crc != entry.Crc32)
                throw new InvalidDataException($"Archive entry failed integrity checks: {entry.FullName}");
        }
    }

    /// <summary>在数据目录的父目录下新建带 guid 的暂存目录（与数据目录同卷，移动文件走快速重命名）；父目录不可写时退回系统临时目录。</summary>
    static string CreateStagingRoot(string dataDir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dataDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!string.IsNullOrEmpty(parent))
        {
            try
            {
                var candidate = Path.Combine(parent, "jb-staging-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch (Exception ex)
            {
                AppLog.Warn("DataBackup.Restore", $"Data dir parent not writable, staging falls back to temp: {parent}", ex);
            }
        }
        var fallback = Path.Combine(TempRoot, "jb-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    /// <summary>把暂存目录的内容整体移入数据目录，并把新写入的文件记入 written、本次新建的目录记入 createdDirs，以便失败回滚。</summary>
    static void MoveStagingIntoDataDir(string stagingRoot, string dataDir, List<string> written, List<string> createdDirs)
    {
        // 先按暂存里的目录结构建好目标目录（含 zip 里的空目录），再逐个移入文件
        var stagingDirs = FsWalk.EnumerateDirectories(stagingRoot).ToList();
        foreach (var dir in stagingDirs)
        {
            var target = Path.Combine(dataDir, Path.GetRelativePath(stagingRoot, dir));
            if (FsWalk.IsExistingLink(target)) throw new IOException("Linked restore destination.");
            if (!Directory.Exists(target)) createdDirs.Add(target);
            Directory.CreateDirectory(target);
        }

        var stagingFiles = FsWalk.EnumerateFiles(stagingRoot).ToList();
        foreach (var file in stagingFiles)
        {
            var target = Path.Combine(dataDir, Path.GetRelativePath(stagingRoot, file));
            var targetDir = Path.GetDirectoryName(target)!;
            if (!Directory.Exists(targetDir)) createdDirs.Add(targetDir);
            Directory.CreateDirectory(targetDir);
            if (FsWalk.IsExistingLink(target)) throw new IOException("Linked restore destination.");
            OnMovingStagedFile?.Invoke(target);
            File.Move(file, target, overwrite: true);
            written.Add(target);
        }
    }

    /// <summary>删掉提交阶段新建、回滚后已空的目录（由深到浅；放回后仍有内容的目录保留）。日志延迟到放回结束后再写。</summary>
    static void RemoveDirectoriesCreatedDuringCommit(List<string> createdDirs, List<Action> deferredLogs)
    {
        foreach (var dir in createdDirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch (Exception ex)
            {
                deferredLogs.Add(() => AppLog.Warn("DataBackup.Restore", $"Failed removing directory created during import {dir}", ex));
            }
        }
    }

    /// <summary>回滚本次导入新写入的文件（逐项容错：单项失败只记日志，不阻断其余回滚）。日志延迟到放回结束后再写。</summary>
    static void RollbackWrittenFiles(List<string> written, List<Action> deferredLogs)
    {
        for (var i = written.Count - 1; i >= 0; i--)
        {
            var path = written[i];
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                deferredLogs.Add(() => AppLog.Warn("DataBackup.Restore", $"Failed to roll back newly written file {path}", ex));
            }
        }
    }

    /// <summary>
    /// 把隔离目录里的文件按原路径逐项放回（单项失败不阻断其余文件回滚）。
    /// 返回放回失败的清单：它们仍留在隔离目录里，调用方据此决定是否保留隔离目录。
    /// </summary>
    static List<(string Original, string Quarantined)> RestoreQuarantine(
        List<(string Original, string Quarantined)> moved, List<Action> deferredLogs)
    {
        var stranded = new List<(string Original, string Quarantined)>();
        for (var i = moved.Count - 1; i >= 0; i--)
        {
            var (original, quarantined) = moved[i];
            try
            {
                if (!File.Exists(quarantined)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                OnRestoringQuarantined?.Invoke(original);
                File.Move(quarantined, original, overwrite: true);
            }
            catch (Exception ex)
            {
                stranded.Add((original, quarantined));
                deferredLogs.Add(() => AppLog.Warn("DataBackup.Restore", $"Failed to restore quarantined file {quarantined} -> {original}", ex));
            }
        }
        return stranded;
    }

    static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("DataBackup.Quarantine", $"Failed to delete {path}", ex);
        }
    }
}
