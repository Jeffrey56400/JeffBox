using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TodoApp.Services;

public static partial class UpdateChecker
{
    const string Repo = "Jeffrey56400/JeffBox";
    const string ApiRoot = "https://api.github.com/repos/" + Repo;
    const int MaxMetadataBytes = 1024 * 1024;
    const long MaxDownloadBytes = 512L * 1024 * 1024;
    static readonly TimeSpan CheckBudget = TimeSpan.FromSeconds(26);
    static readonly string[] MirrorPrefixes = ["https://gh-proxy.com/", "https://ghfast.top/"];
    internal const string RawFeed = "https://raw.githubusercontent.com/" + Repo + "/updates/latest.json";
    internal const string CdnFeed = "https://cdn.jsdelivr.net/gh/" + Repo + "@updates/latest.json";
    internal const string FastlyFeed = "https://fastly.jsdelivr.net/gh/" + Repo + "@updates/latest.json";

    [GeneratedRegex(@"^[vV]?(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\z", RegexOptions.CultureInvariant)]
    private static partial Regex StableVersion();
    internal static bool IsStableTag(string tag) => StableVersion().IsMatch(tag);

    static bool ValidDigest(string digest) => digest.Length == 64 && digest.All(char.IsAsciiHexDigit);

    internal static bool ValidName(string name, string tag) =>
        name is "JeffBox.exe" or "JeffBox-SelfContained.exe" or FastBinary or FastArchive ||
        name == $"JeffBox-Setup-{NormalizeDisplayVersion(tag)}.exe";

    static List<ReleaseAsset> ParseAssets(JsonElement root, string tag)
    {
        var assets = new List<ReleaseAsset>();
        if (!root.TryGetProperty("assets", out var entries) || entries.ValueKind != JsonValueKind.Array) return assets;
        foreach (var item in entries.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String ||
                n.GetString() is not string name || !ValidName(name, tag) ||
                !item.TryGetProperty("digest", out var d) || d.ValueKind != JsonValueKind.String ||
                d.GetString() is not string hash || !hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                !ValidDigest(hash[7..])) continue;
            long id = 0, size = 0;
            if (item.TryGetProperty("size", out var length) &&
                (length.ValueKind != JsonValueKind.Number || !length.TryGetInt64(out size) ||
                 size is <= 0 or > MaxDownloadBytes)) continue;
            if (item.TryGetProperty("id", out var assetId) && assetId.ValueKind == JsonValueKind.Number)
                assetId.TryGetInt64(out id);
            if (assets.Any(a => a.Name == name)) throw new JsonException("Ambiguous release asset.");
            assets.Add(new(name, hash[7..], size, Math.Max(0, id)));
        }
        return assets;
    }

    internal static ReleaseInfo? ParseChecksums(string contents, string? expectedTag = null)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        var tag = expectedTag;
        foreach (var line in contents.TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 2 || !ValidDigest(fields[0])) continue;
            var name = fields[1].TrimStart('*');
            if (!entries.TryAdd(name, fields[0])) return null;
            const string prefix = "JeffBox-Setup-";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(".exe", StringComparison.Ordinal)) continue;
            string version = name[prefix.Length..^4];
            if (!IsStableTag(version) || tag != null && CompareVersions(tag, version) != 0) return null;
            tag = "v" + NormalizeDisplayVersion(version);
        }
        if (tag == null || !IsStableTag(tag) || !entries.ContainsKey("JeffBox.exe")) return null;
        return new(tag, $"{ReleasesPageUrl}/tag/{tag}")
        {
            Assets = entries.Where(p => ValidName(p.Key, tag)).Select(p => new ReleaseAsset(p.Key, p.Value, 0)).ToArray()
        };
    }

    static bool IsAllowedRedirect(Uri destination, Uri origin)
    {
        if (destination.Scheme != Uri.UriSchemeHttps || !destination.IsDefaultPort ||
            !string.IsNullOrEmpty(destination.UserInfo)) return false;
        if (destination.IdnHost == origin.IdnHost) return true;
        return destination.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com"
            or "github-releases.githubusercontent.com" or "github-production-release-asset-2e65be.s3.amazonaws.com";
    }

    static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, string accept,
        CancellationToken ct, long offset = 0, long? end = null)
    {
        var origin = new Uri(url);
        var uri = origin;
        for (int i = 0; i < 5; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd(accept);
            request.Headers.UserAgent.ParseAdd(UserAgentValue);
            if (offset > 0 || end.HasValue) request.Headers.Range = new RangeHeaderValue(offset, end);
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connect.CancelAfter(HttpTimeout);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connect.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is < 300 or >= 400)
            {
                if (response.RequestMessage?.RequestUri is { } final && !IsAllowedRedirect(final, origin))
                {
                    response.Dispose();
                    throw new InvalidDataException("Unexpected update endpoint.");
                }
                return response;
            }
            using (response)
            {
                if (response.Headers.Location == null || !Uri.TryCreate(uri, response.Headers.Location, out var next)
                    || !IsAllowedRedirect(next, origin))
                    throw new InvalidDataException("Unexpected release redirect.");
                uri = next;
            }
        }
        throw new HttpRequestException("Too many redirects.");
    }

    static async Task<string> MetadataAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HttpTimeout);
        using var response = await SendAsync(client, url, url == LatestReleaseApiUrl ?
            "application/vnd.github+json" : "*/*", timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxMetadataBytes)
            throw new InvalidDataException("Oversized release metadata.");
        using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var bytes = new byte[16384];
        int read;
        while ((read = await body.ReadAsync(bytes, timeout.Token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > MaxMetadataBytes)
                throw new InvalidDataException("Oversized release metadata.");
            output.Write(bytes, 0, read);
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    static async Task<UpdateCheckResult> QueryRoutesAsync(string current, HttpClient client,
        bool mirrors, CancellationToken ct, UpdateDiagnostics? diagnostics)
    {
        var display = NormalizeDisplayVersion(current);
        ct.ThrowIfCancellationRequested();
        if (!TryParseSemVer(current, out _, out _))
            return new(UpdateStatus.Failed, display, ErrorMessage: "Invalid current version");

        var match = await SelectFeedAsync(client, mirrors, ct, diagnostics).ConfigureAwait(false);
        if (match.Info is not { } best)
            return new(UpdateStatus.Failed, display, ErrorMessage: match.Error ?? "Network timeout");
        var status = IsNewerVersion(current, best.TagName) ? UpdateStatus.UpdateAvailable : UpdateStatus.UpToDate;
        return new(status, display, NormalizeDisplayVersion(best.TagName), $"{ReleasesPageUrl}/tag/{best.TagName}")
        {
            Source = new Uri(match.Url).Host, Assets = best.Assets
        };
    }

    internal const string ConflictingFeeds = "Inconsistent project mirrors";
    sealed record FeedMatch(int Rank, string Url, ReleaseInfo? Info, string? Error);

    static bool Disagree(ReleaseInfo left, ReleaseInfo right) =>
        CompareVersions(left.TagName, right.TagName) != 0 ||
        left.Assets.Any(a => right.Assets.Any(b => b.Name == a.Name &&
            (!b.Sha256.Equals(a.Sha256, StringComparison.OrdinalIgnoreCase) ||
              a.Size > 0 && b.Size > 0 && a.Size != b.Size)));

    // The same bounded selection is used for discovering releases and fetching missing digests.
    static async Task<FeedMatch> SelectFeedAsync(HttpClient client, bool mirrors, CancellationToken ct,
        UpdateDiagnostics? diagnostics, string? tag = null, string? asset = null)
    {
        ct.ThrowIfCancellationRequested();
        var routes = MetadataRoutes(mirrors);
        int first = tag == null ? 0 : 1;
        var stage = tag == null ? RouteStage.Feed : RouteStage.Checksum;
        if (tag != null) routes[1] = $"{ReleasesPageUrl}/download/{tag}/SHA256SUMS.txt";
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(CheckBudget);
        var token = budget.Token;
        async Task<FeedMatch> ReadRoute(int index)
        {
            string route = routes[index];
            int count = 0;
            long start = 0;
            try
            {
                if (index > first) await Task.Delay(260 * (index - first), token).ConfigureAwait(false);
                for (int attempt = 0; ; attempt++)
                {
                    start = System.Diagnostics.Stopwatch.GetTimestamp();
                    count = attempt + 1;
                    try
                    {
                        var text = await MetadataAsync(client, route, token).ConfigureAwait(false);
                        var info = index == 1 ? ParseChecksums(text, tag) : ParseReleaseJson(text);
                        token.ThrowIfCancellationRequested();
                        if (info == null || !IsStableTag(info.TagName) || index >= 2 && info.Assets.Count == 0 ||
                            tag != null && CompareVersions(info.TagName, tag) != 0 ||
                            asset != null && !info.Assets.Any(a => a.Name == asset))
                        {
                            diagnostics?.Record(stage, route, attempt: count, start: start, failure: new InvalidDataException());
                            return new(index, route, null, "Invalid release metadata");
                        }
                        diagnostics?.Record(stage, route, attempt: count, start: start);
                        return new(index, route, info, null);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode is { } code && (int)code is >= 400 and < 500
                        && code != HttpStatusCode.RequestTimeout)
                    {
                        diagnostics?.Record(stage, route, attempt: count, start: start, failure: ex);
                        return new(index, route, null, $"HTTP {(int)code}");
                    }
                    catch (Exception ex) when (attempt == 0 && !token.IsCancellationRequested &&
                        ex is HttpRequestException or IOException or OperationCanceledException)
                    {
                        diagnostics?.Record(stage, route, attempt: count, start: start, failure: ex);
                        await Task.Delay(400 + 80 * index, token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
            {
                string reason = ex is HttpRequestException { StatusCode: { } code } ? $"HTTP {(int)code}" : ex.GetType().Name;
                if (!token.IsCancellationRequested)
                {
                    diagnostics?.Record(stage, route, attempt: count, start: start, failure: ex);
                    AppLog.Warn("Update.Route", $"{new Uri(route).Host} {reason}");
                }
                return new(index, route, null, reason);
            }
        }

        var pending = Enumerable.Range(first, routes.Length-first).Select(ReadRoute).ToList();
        var finished = new bool[routes.Length];
        FeedMatch? best = null;
        string? primaryError = null;
        bool conflict = false;
        TimeSpan cutoff = CheckBudget;
        void FinishWithin(TimeSpan grace)
        {
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(began);
            if (elapsed + grace >= cutoff) return;
            cutoff = elapsed + grace;
            budget.CancelAfter(grace);
        }
        try
        {
            while (pending.Count > 0)
            {
                var next = await Task.WhenAny(pending).WaitAsync(token).ConfigureAwait(false);
                pending.Remove(next);
                var candidate = await next.ConfigureAwait(false);
                finished[candidate.Rank] = true;
                if (candidate.Rank == first) primaryError = candidate.Error;
                if (candidate.Info is { } info)
                {
                    if (best?.Info is { } previous && Disagree(previous, info))
                    {
                        diagnostics?.Record(RouteStage.Conflict, candidate.Url);
                        if (best.Rank >= 3 && candidate.Rank >= 3) conflict = true;
                    }
                    if (best == null && candidate.Rank > first)
                        diagnostics?.Record(RouteStage.Alternate, candidate.Url);
                    // API, direct release checksum, project branch, then its two CDN replicas.
                    if (best == null || candidate.Rank < best.Rank) best = candidate;
                    FinishWithin(TimeSpan.FromSeconds(candidate.Rank <= 1 ? 2 : 3));
                }
                if (best == null) continue;
                // Wait for other mirrors as well if no direct source is available.
                if (best.Rank < 3 && Enumerable.Range(first, best.Rank-first).All(r => finished[r])) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // A valid alternate may be ready even when an origin stalls.
        }
        finally { budget.Cancel(); }
        ct.ThrowIfCancellationRequested();
        if (best == null) return new(-1, "", null, primaryError);
        if (conflict && best.Rank >= 3) return new(-1, "", null, ConflictingFeeds);
        diagnostics?.Record(RouteStage.Chosen, best.Url);
        return best;
    }
}
