using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace TodoApp.Services;

internal sealed record DownloadProgress(string Host, int Attempt, long Bytes, long Total);
internal sealed record VerifiedUpdate(string Path, ReleaseAsset Asset, string Version, string Host);

public static partial class UpdateChecker
{
    const string FastBinary = "JeffBox-SelfContainedFast.exe";
    const string FastArchive = "JeffBox-SelfContainedFast.zip";

    internal static async Task<VerifiedUpdate> DownloadAsync(UpdateCheckResult release, string name,
        string parent, bool useMirrors, IProgress<DownloadProgress>? progress, CancellationToken ct,
        HttpClient? httpClient = null, UpdateDiagnostics? diagnostics = null)
    {
        if (name == FastBinary &&
            release.Assets.FirstOrDefault(a => a.Name == name) is { } binary &&
            ValidDigest(binary.Sha256) && binary.Size is >= 0 and <= MaxDownloadBytes &&
            release.Assets.Any(a => a.Name == FastArchive && ValidDigest(a.Sha256)))
        {
            VerifiedUpdate? package = null;
            try
            {
                package = await DownloadAssetAsync(release, FastArchive, parent, useMirrors, progress, ct, httpClient, diagnostics)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or TimeoutException or HttpRequestException)
            {
                diagnostics?.Record(RouteStage.Fallback, failure: ex);
                AppLog.Warn("Update.Archive", "Archive unavailable, trying the verified executable.", ex);
            }
            if (package != null)
            {
                var extracted = await UnpackFastAsync(package, binary, ct).ConfigureAwait(false);
                diagnostics?.Record(RouteStage.Unpack, package.Host, binary.Size);
                return extracted;
            }
        }
        return await DownloadAssetAsync(release, name, parent, useMirrors, progress, ct, httpClient, diagnostics).ConfigureAwait(false);
    }

    static async Task<VerifiedUpdate> UnpackFastAsync(VerifiedUpdate package, ReleaseAsset binary, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetDirectoryName(package.Path)!, FastBinary);
        var staging = path + ".part";
        try
        {
            using var zip = ZipFile.OpenRead(package.Path);
            if (zip.Entries.Count != 1 || zip.Entries[0] is not { FullName: FastBinary } entry ||
                entry.Length is < 2 or > MaxDownloadBytes || binary.Size > 0 && entry.Length != binary.Size)
                throw new InvalidDataException("Unexpected update package contents.");
            using var input = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (output.Position + n > entry.Length || !ValidHeader(buffer, n, output.Position, false))
                        throw new InvalidDataException("Unexpected executable in update archive.");
                    hash.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
                if (output.Position != entry.Length ||
                    !Convert.ToHexString(hash.GetHashAndReset()).Equals(binary.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Executable checksum mismatch.");
                output.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(staging, path);
            return package with { Path = path, Asset = binary };
        }
        finally
        {
            foreach (string file in new[] { package.Path, staging })
                try { File.Delete(file); }
                catch (Exception ex) { AppLog.Warn("Update.Archive", "Archive cleanup failed.", ex); }
        }
    }

    static bool ValidHeader(byte[] bytes, int count, long position, bool zip)
    {
        ReadOnlySpan<byte> magic = zip ? "PK\u0003\u0004"u8 : "MZ"u8;
        if (position >= magic.Length) return true;
        var length = Math.Min(count, magic.Length - (int)position);
        return bytes.AsSpan(0, length).SequenceEqual(magic.Slice((int)position, length));
    }

    static async Task<VerifiedUpdate> DownloadAssetAsync(UpdateCheckResult release, string name,
        string parent, bool useMirrors, IProgress<DownloadProgress>? progress, CancellationToken ct, HttpClient? httpClient, UpdateDiagnostics? diagnostics)
    {
        var version = release.LatestVersion;
        if (release.Status != UpdateStatus.UpdateAvailable || version == null || !IsStableTag(version) ||
            !IsNewerVersion(release.CurrentVersion, version) || !ValidName(name, version))
            throw new InvalidDataException("Invalid update request.");
        var client = httpClient ?? LazyClient.Value;
        var tag = "v" + NormalizeDisplayVersion(version);
        var canonical = $"{ReleasesPageUrl}/download/{tag}/";
        var asset = release.Assets.FirstOrDefault(a => a.Name == name);
        if (asset == null)
            asset = await FindAssetAsync(client, tag, name, useMirrors, ct, diagnostics).ConfigureAwait(false);
        if (asset == null || !ValidDigest(asset.Sha256) || asset.Size is < 0 or > MaxDownloadBytes)
            throw new InvalidDataException("Missing release checksum.");

        var direct = canonical + name;
        var routes = new List<string> { direct };
        if (asset.AssetId > 0) routes.Add($"{ApiRoot}/releases/assets/{asset.AssetId}");
        if (useMirrors) routes.AddRange(MirrorPrefixes.Select(prefix => prefix + direct));

        ct.ThrowIfCancellationRequested();
        var dir = Directory.CreateDirectory(Path.Combine(parent, Guid.NewGuid().ToString("N"))).FullName;
        var target = Path.Combine(dir, name);
        var temp = target + ".part";
        int attempt = 0;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        try
        {
            using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            for (int round = 0; round < 3; round++)
            {
                if (round > 0) await Task.Delay(500 * round, token).ConfigureAwait(false);
                foreach (var route in routes)
                {
                    token.ThrowIfCancellationRequested();
                    var host = new Uri(route).Host;
                    var report = new DownloadProgress(host, ++attempt, file.Length, asset.Size);
                    progress?.Report(report);
                    long began = System.Diagnostics.Stopwatch.GetTimestamp();
                    diagnostics?.Record(RouteStage.Download, host, file.Length, attempt);
                    try
                    {
                        await FetchAsync(client, route, asset, file, progress, report, token, diagnostics).ConfigureAwait(false);
                        await file.FlushAsync(token).ConfigureAwait(false);
                        file.Position = 0;
                        var digest = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
                        if (!string.Equals(Convert.ToHexString(digest), asset.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Download checksum mismatch.");
                        file.Flush(true);
                        file.Close();
                        File.Move(temp, target);
                        diagnostics?.Record(RouteStage.Verify, host, new FileInfo(target).Length, attempt, began);
                        return new(target, asset, version, host);
                    }
                    catch (Exception ex) when (file.CanWrite && !token.IsCancellationRequested &&
                        ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                    {
                        diagnostics?.Record(RouteStage.Download, host, file.Length, attempt, began, ex);
                        if (ex is InvalidDataException ||
                            ex is HttpRequestException { StatusCode: HttpStatusCode.RequestedRangeNotSatisfiable } ||
                            asset.Size > 0 && file.Length >= asset.Size)
                        {
                            file.SetLength(0);
                            file.Position = 0;
                        }
                        AppLog.Warn("Update.Download", $"{host} attempt {attempt}: {ex.GetType().Name}");
                    }
                }
            }
            throw new IOException("No source returned a complete verified file.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Update download timed out.");
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) { AppLog.Warn("Update.Temp", "Could not remove a partial download.", ex); }
        }
    }

    static async Task<ReleaseAsset?> FindAssetAsync(HttpClient client, string tag, string name,
        bool mirrors, CancellationToken ct, UpdateDiagnostics? diagnostics)
    {
        // Never obtain checksums from binary proxies. Only use metadata for this exact release.
        var direct = $"{ReleasesPageUrl}/download/{tag}/SHA256SUMS.txt";
        string[] feeds = mirrors ? [direct, RawFeed, CdnFeed, FastlyFeed] : [direct, RawFeed];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(CheckBudget);
        foreach (var source in feeds)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var text = await MetadataAsync(client, source, budget.Token).ConfigureAwait(false);
                var info = source == direct ? ParseChecksums(text, tag) : ParseReleaseJson(text);
                if (info != null && IsStableTag(info.TagName) && CompareVersions(info.TagName, tag) == 0 &&
                    info.Assets.FirstOrDefault(a => a.Name == name) is { } asset)
                {
                    diagnostics?.Record(RouteStage.Checksum, source, start: start);
                    return asset;
                }
                diagnostics?.Record(RouteStage.Checksum, source, start: start, failure: new InvalidDataException());
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or InvalidDataException)
            {
                ct.ThrowIfCancellationRequested();
                diagnostics?.Record(RouteStage.Checksum, source, start: start, failure: ex);
                if (budget.IsCancellationRequested) break;
                AppLog.Warn("Update.Asset", $"{new Uri(source).Host} {ex.GetType().Name}");
            }
        }
        return null;
    }

    static async Task FetchAsync(HttpClient client, string route, ReleaseAsset asset, FileStream file,
        IProgress<DownloadProgress>? progress, DownloadProgress report, CancellationToken ct, UpdateDiagnostics? diagnostics)
    {
        long offset = file.Length;
        using var response = await SendAsync(client, route, "application/octet-stream", ct, offset).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            if (headers.ContentRange is not { Unit: "bytes" } range || range.From != offset ||
                range.Length is > MaxDownloadBytes || asset.Size > 0 && range.Length != null && asset.Size != range.Length)
                throw new InvalidDataException("Invalid resume offset.");
            if (offset > 0) diagnostics?.Record(RouteStage.Resume, route, offset, report.Attempt);
        }
        else if (response.StatusCode == HttpStatusCode.OK)
        {
            if (offset > 0) diagnostics?.Record(RouteStage.Restart, route, offset, report.Attempt);
            offset = 0;
            file.SetLength(0);
        }
        else throw new InvalidDataException("Unexpected download response.");
        if (headers.ContentType?.MediaType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true ||
            headers.ContentLength is > MaxDownloadBytes ||
            asset.Size > 0 && headers.ContentLength + offset > asset.Size)
            throw new InvalidDataException("Unexpected update body.");
        long expected = asset.Size > 0 ? asset.Size : headers.ContentRange?.Length ??
            (headers.ContentLength.HasValue ? headers.ContentLength.Value + offset : 0);
        file.Position = offset;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(TimeSpan.FromSeconds(20));
        using var stream = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        var bytes = new byte[81920];
        long lastProgress = 0;
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(20));
            int n = await stream.ReadAsync(bytes, idle.Token).ConfigureAwait(false);
            if (n == 0) break;
            if (file.Position + n > MaxDownloadBytes || expected > 0 && file.Position + n > expected)
                throw new InvalidDataException("Download exceeded the published length.");
            if (!ValidHeader(bytes, n, file.Position, asset.Name == FastArchive))
                throw new InvalidDataException("Unexpected update file header.");
            await file.WriteAsync(bytes.AsMemory(0, n), ct).ConfigureAwait(false);
            long now = Environment.TickCount64;
            if (now - lastProgress >= 125)
            {
                lastProgress = now;
                progress?.Report(report with { Bytes = file.Position, Total = expected });
            }
        }
        if (file.Length < 2 || expected > 0 && file.Length != expected)
            throw new IOException("Incomplete response.");
        progress?.Report(report with { Bytes = file.Length, Total = expected });
    }
}
