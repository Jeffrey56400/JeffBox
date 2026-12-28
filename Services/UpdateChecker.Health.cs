using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;

namespace TodoApp.Services;

internal sealed record RouteProbe(string Host, int Milliseconds, string Status, ReleaseInfo? Feed = null,
    bool Payload = false, bool? Ranges = null)
{
    internal bool Ok => Payload ? Ranges != null : Feed != null;
    internal string Format()
    {
        var status = Status.StartsWith("HTTP ", StringComparison.Ordinal) ? Status : Loc.Get(Status);
        return $"{Loc.Get(Payload ? "Route.Download" : "Route.Feed")}   ·   {Host}   ·   {Milliseconds} ms   ·   " +
               (Feed == null ? status : Feed.TagName + "   " + status);
    }
}

internal sealed record RouteReport(RouteProbe[] Feeds, RouteProbe[] Downloads, bool Sampled)
{
    internal bool Differs
    {
        get
        {
            var valid = Feeds.Where(x => x.Feed != null).Select(x => x.Feed!).ToArray();
            return valid.Select(x => x.TagName).Distinct().Skip(1).Any() ||
                valid.SelectMany(x => x.Assets).GroupBy(a => a.Name).Any(g => g.Select(a => a.Sha256)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any());
        }
    }

    public override string ToString()
    {
        var rows = new List<string>{Sampled
            ? Loc.F("P.HealthSummary",Feeds.Count(f=>f.Ok),Feeds.Length,Downloads.Count(f=>f.Ok),Downloads.Length)
            : Loc.F("P.HealthFeeds",Feeds.Count(f=>f.Ok),Feeds.Length)};
        if (Differs) rows.Add(Loc.Get("P.HealthVersions"));
        rows.AddRange(Feeds.Select(f => f.Format()));
        rows.AddRange(Downloads.Select(d => d.Format()));
        if (Sampled && Downloads.Length == 0) rows.Add(Loc.Get("P.HealthSkipped"));
        return string.Join(Environment.NewLine, rows);
    }
}

public static partial class UpdateChecker
{
    static string[] MetadataRoutes(bool mirrors) => mirrors
        ? [LatestReleaseApiUrl, $"{ReleasesPageUrl}/latest/download/SHA256SUMS.txt", RawFeed, CdnFeed, FastlyFeed]
        : [LatestReleaseApiUrl, $"{ReleasesPageUrl}/latest/download/SHA256SUMS.txt", RawFeed];

    static List<string> DownloadRoutes(string tag, ReleaseAsset asset, bool mirrors)
    {
        var direct = $"{ReleasesPageUrl}/download/{tag}/{asset.Name}";
        var routes = new List<string> { direct };
        if (asset.AssetId > 0) routes.Add($"{ApiRoot}/releases/assets/{asset.AssetId}");
        if (mirrors) routes.AddRange(MirrorPrefixes.Select(prefix => prefix + direct));
        return routes;
    }

    internal static async Task<RouteReport> ProbeRoutesAsync(bool mirrors, bool sample,
        CancellationToken ct, HttpClient? httpClient = null)
    {
        ct.ThrowIfCancellationRequested();
        using var dedicated = httpClient == null ? new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseDrainSize = 0,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        })
        { Timeout = Timeout.InfiniteTimeSpan } : null;
        var client = httpClient ?? dedicated!;

        async Task<RouteProbe> Inspect(string url, int index, ReleaseAsset? asset = null)
        {
            var host = new Uri(url).Host;
            long start = Stopwatch.GetTimestamp();
            RouteProbe Result(string key, ReleaseInfo? info = null, bool? ranges = null) =>
                new(host, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds, key, info, asset != null, ranges);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(HttpTimeout);
            var token = limit.Token;
            try
            {
                if (asset == null)
                {
                    var text = await MetadataAsync(client, url, token).ConfigureAwait(false);
                    var info = index == 1 ? ParseChecksums(text) : ParseReleaseJson(text);
                    if (info == null || !IsStableTag(info.TagName) || !info.Assets.Any(a => a.Name == "JeffBox.exe"))
                        return Result("P.HealthInvalid");
                    return Result("P.Available", info);
                }
                using var response = await SendAsync(client, url, "application/octet-stream", token, 1, 1024).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var headers = response.Content.Headers;
                if (headers.ContentType?.MediaType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true)
                    return Result("P.HealthInvalid");
                bool partial = response.StatusCode == HttpStatusCode.PartialContent;
                if (partial)
                {
                    if (headers.ContentRange is not { Unit: "bytes", From: 1, To: 1024 } range ||
                        asset.Size > 0 && range.Length != asset.Size || headers.ContentLength is not (1024 or null))
                        return Result("P.HealthInvalid");
                }
                else if (response.StatusCode != HttpStatusCode.OK ||
                    asset.Size > 0 && headers.ContentLength.HasValue && asset.Size != headers.ContentLength)
                    return Result("P.HealthInvalid");
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                byte[] bytes = new byte[partial ? 1024 : 2];
                await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                if (partial ? bytes[0] != 'Z' : bytes[0] != 'M' || bytes[1] != 'Z') return Result("P.HealthInvalid");
                return Result(partial ? "P.HealthRange" : "P.HealthRestart", ranges: partial);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { return Result("Route.Timeout"); }
            catch (HttpRequestException ex) { return Result(ex.StatusCode is { } status ? $"HTTP {(int)status}" : "Route.Network"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            { return Result("P.HealthInvalid"); }
        }

        var feeds = await Task.WhenAll(MetadataRoutes(mirrors).Select((url, i) => Inspect(url, i))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var chosen = feeds.FirstOrDefault(x => x.Ok)?.Feed;
        if (!sample || chosen == null) return new(feeds, [], sample);
        var tag = "v" + NormalizeDisplayVersion(chosen.TagName);
        var asset = chosen.Assets.First(a => a.Name == "JeffBox.exe");
        var downloads = await Task.WhenAll(DownloadRoutes(tag, asset, mirrors).Select((url, i) => Inspect(url, i, asset))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new(feeds, downloads, true);
    }
}
