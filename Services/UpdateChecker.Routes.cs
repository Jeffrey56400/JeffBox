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
        CancellationToken ct, long offset = 0)
    {
        var origin = new Uri(url);
        var uri = origin;
        for (int i = 0; i < 5; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd(accept);
            request.Headers.UserAgent.ParseAdd(UserAgentValue);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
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

        string[] routes = mirrors
            ? [LatestReleaseApiUrl, $"{ReleasesPageUrl}/latest/download/SHA256SUMS.txt", RawFeed, CdnFeed, FastlyFeed]
            : [LatestReleaseApiUrl, $"{ReleasesPageUrl}/latest/download/SHA256SUMS.txt", RawFeed];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(CheckBudget);
        var token = budget.Token;
        async Task<(int Index, ReleaseInfo? Info, string? Error)> ReadRoute(int index)
        {
            string route = routes[index];
            int count = 0;
            long start = 0;
            try
            {
                if (index > 0) await Task.Delay(450 * index, token).ConfigureAwait(false);
                for (int attempt = 0; ; attempt++)
                {
                    start = System.Diagnostics.Stopwatch.GetTimestamp();
                    count = attempt + 1;
                    try
                    {
                        var text = await MetadataAsync(client, route, token).ConfigureAwait(false);
                        var info = index == 1 ? ParseChecksums(text) : ParseReleaseJson(text);
                        if (info == null || !IsStableTag(info.TagName) || index >= 2 && info.Assets.Count == 0)
                        {
                            diagnostics?.Record(RouteStage.Feed, route, attempt: count, start: start, failure: new InvalidDataException());
                            return (index, null, "Invalid release metadata");
                        }
                        diagnostics?.Record(RouteStage.Feed, route, attempt: count, start: start);
                        return (index, info, null);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode is { } code && (int)code is >= 400 and < 500
                        && code != HttpStatusCode.RequestTimeout)
                    {
                        diagnostics?.Record(RouteStage.Feed, route, attempt: count, start: start, failure: ex);
                        return (index, null, $"HTTP {(int)code}");
                    }
                    catch (Exception ex) when (attempt == 0 && !token.IsCancellationRequested &&
                        ex is HttpRequestException or IOException or OperationCanceledException)
                    {
                        diagnostics?.Record(RouteStage.Feed, route, attempt: count, start: start, failure: ex);
                        await Task.Delay(400 + 80 * index, token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
            {
                string reason = ex is HttpRequestException { StatusCode: { } code } ? $"HTTP {(int)code}" : ex.GetType().Name;
                if (!token.IsCancellationRequested)
                {
                    diagnostics?.Record(RouteStage.Feed, route, attempt: count, start: start, failure: ex);
                    AppLog.Warn("Update.Route", $"{new Uri(route).Host} {reason}");
                }
                return (index, null, reason);
            }
        }

        var pending = Enumerable.Range(0, routes.Length).Select(ReadRoute).ToList();
        string? primaryError = null;
        ReleaseInfo? best = null;
        int source = -1;
        try
        {
            while (pending.Count > 0)
            {
                var next = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(next);
                ct.ThrowIfCancellationRequested();
                var (index, info, error) = await next.ConfigureAwait(false);
                if (index == 0) primaryError = error;
                if (info == null) continue;
                int order = best == null ? 1 : CompareVersions(info.TagName, best.TagName);
                if (order > 0 || order == 0 &&
                    ((best!.Assets.Count == 0 && info.Assets.Count > 0) ||
                    (index < source && info.Assets.Count >= best.Assets.Count)))
                {
                    best = info;
                    source = index;
                }
                // The API is authoritative. An older CDN entry must not mask a newer release.
                if (index == 0 || primaryError != null && index == 1) break;
            }
        }
        finally { budget.Cancel(); }

        ct.ThrowIfCancellationRequested();
        if (best == null) return new(UpdateStatus.Failed, display, ErrorMessage: primaryError ?? "Network timeout");
        diagnostics?.Record(RouteStage.Chosen, routes[source]);
        var status = IsNewerVersion(current, best.TagName) ? UpdateStatus.UpdateAvailable : UpdateStatus.UpToDate;
        return new(status, display, NormalizeDisplayVersion(best.TagName), $"{ReleasesPageUrl}/tag/{best.TagName}")
        {
            Source = new Uri(routes[source]).Host, Assets = best.Assets
        };
    }
}
