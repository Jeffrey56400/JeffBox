using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoApp;
using TodoApp.Services;

namespace JeffBox.Tests;

public class V14UpdateTests
{
    sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token) =>
            send(message, token);
    }

    static readonly byte[] Payload = Encoding.UTF8.GetBytes("MZ-approved-binary-payload");
    static readonly string Digest = Convert.ToHexString(SHA256.HashData(Payload));
    static readonly ReleaseAsset Asset = new("JeffBox.exe", Digest, Payload.Length, 9988);
    static UpdateCheckResult Release => new(UpdateStatus.UpdateAvailable, "1.3.0", "1.4.0") { Assets = [Asset] };
    static string Metadata => JsonSerializer.Serialize(new
    {
        tag_name = "v1.4.0", html_url = "https://unrelated.invalid",
        assets = new[] { new { name = "JeffBox.exe", size = Payload.Length, id = 9988, digest = "sha256:" + Digest } }
    });

    static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task Metadata_ApiUnavailable_UsesDirectChecksumsBeforeMirrors()
    {
        using var sb = new SandboxScope();
        var routes = new ConcurrentQueue<string>();
        using var client = new HttpClient(new Handler((request, _) =>
        {
            var host = request.RequestUri!.Host;
            routes.Enqueue(host);
            return Task.FromResult(host == "github.com"
                ? Text($"{Digest}  JeffBox.exe\n{Digest}  JeffBox-Setup-1.4.0.exe\n")
                : new HttpResponseMessage(HttpStatusCode.Forbidden));
        }));
        var trace = new UpdateDiagnostics();
        var response = await UpdateChecker.CheckLatestAsync("1.3.0", httpClient: client, useMirrors: false, diagnostics: trace);
        Assert.Contains(trace.Snapshot(), e => e.Host == "api.github.com" && e.Error == "HTTP 403");
        Assert.Contains(trace.Snapshot(), e => e.Stage == RouteStage.Chosen && e.Host == "github.com");
        Assert.Equal(UpdateStatus.UpdateAvailable, response.Status);
        Assert.Equal("1.4.0", response.LatestVersion);
        Assert.Equal("github.com", response.Source);
        Assert.Equal(Digest, response.Assets.Single(a => a.Name == Asset.Name).Sha256);
        Assert.DoesNotContain(routes, host => host.EndsWith("jsdelivr.net", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task BlockedGithub_UsesProjectCdnFeed_AndNeverNavigatesToPayloadUrl()
    {
        using var sb = new SandboxScope();
        using var client = new HttpClient(new Handler((req, _) => Task.FromResult(
            req.RequestUri!.AbsoluteUri == UpdateChecker.CdnFeed ? Text(Metadata) :
            new HttpResponseMessage(HttpStatusCode.Forbidden))));
        var result = await UpdateChecker.CheckLatestAsync("1.3.0", httpClient: client);
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("cdn.jsdelivr.net", result.Source);
        Assert.Equal(UpdateChecker.ReleasesPageUrl + "/tag/v1.4.0", result.ReleaseUrl);
        Assert.Equal(Asset, Assert.Single(result.Assets));
    }

    [Fact]
    public async Task NonReleaseAndUnexpectedRedirect_AreNeverOffered()
    {
        using var sb = new SandboxScope();
        Assert.Null(UpdateChecker.ParseReleaseJson("""{"tag_name":"v9.9.9","draft":true}"""));
        Assert.Null(UpdateChecker.ParseReleaseJson("""{"tag_name":"v9.9.9","prerelease":true}"""));
        Assert.False(UpdateChecker.IsStableTag("v2.0.0-rc"));
        Assert.Null(UpdateChecker.ParseChecksums($"{Digest} JeffBox.exe\n{Digest} JeffBox.exe", "v1.4.0"));
        using var client = new HttpClient(new Handler((req, _) =>
        {
            Assert.NotEqual("unrelated.invalid", req.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
                { Headers = { Location = new Uri("https://unrelated.invalid/update") } });
        }));
        var result = await UpdateChecker.CheckLatestAsync("1.3.0", httpClient: client, useMirrors: false);
        Assert.Equal(UpdateStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Download_RecoversAcrossDirectApiAndRelay_OnlyPublishesVerifiedBytes()
    {
        using var sb = new SandboxScope();
        var routes = new List<string>();
        using var client = new HttpClient(new Handler((req, _) =>
        {
            var host = req.RequestUri!.Host;
            routes.Add(host);
            if (host == "github.com") throw new HttpRequestException("offline");
            var bytes = Payload.ToArray();
            if (host == "api.github.com") bytes[2] = 0;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }));
        var trace = new UpdateDiagnostics();
        var result = await UpdateChecker.DownloadAsync(Release, Asset.Name, sb.TempDir, true, null, default, client, trace);
        Assert.Contains(trace.Snapshot(), e => e.Host == "api.github.com" && e.Error == "Invalid");
        Assert.Contains(trace.Snapshot(), e => e.Host == "gh-proxy.com" && e.Stage == RouteStage.Verify);
        Assert.Equal(["github.com", "api.github.com", "gh-proxy.com"], routes);
        Assert.Equal(Payload, File.ReadAllBytes(result.Path));
        Assert.Empty(Directory.GetFiles(sb.TempDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Download_RequestsTheMissingRangeOnAnAlternateRoute()
    {
        using var sb = new SandboxScope();
        int n = 0;
        using var client = new HttpClient(new Handler((req, _) =>
        {
            if (++n == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent(Payload[..5]) });
            Assert.Equal(5L, req.Headers.Range!.Ranges.Single().From);
            var content = new ByteArrayContent(Payload[5..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(5, Payload.Length - 1, Payload.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        }));
        var trace = new UpdateDiagnostics();
        var result = await UpdateChecker.DownloadAsync(Release, Asset.Name, sb.TempDir, false, null, default, client, trace);
        Assert.Contains(trace.Snapshot(), e => e.Stage == RouteStage.Resume && e.Bytes == 5);
        Assert.Equal(Payload, File.ReadAllBytes(result.Path));
        Assert.Equal(2, n);
    }

    [Fact]
    public void DiagnosticReportIsBoundedAndHasNoQueryStringsPathsOrExceptionDetails()
    {
        var trace = new UpdateDiagnostics();
        for (int i = 0; i < 80; i++)
            trace.Record(RouteStage.Download, "https://example.org/private?secret=123", i, i, failure: new IOException(@"D:\private\text"));
        Assert.Equal(64, trace.Snapshot().Length);
        var report = trace.ToString();
        Assert.Contains("example.org", report);
        Assert.DoesNotContain("private", report);
        Assert.DoesNotContain("secret", report);
    }

    [Fact]
    public async Task Download_RejectsAllBadBytes_AndCancellationLeavesNoExecutable()
    {
        using var sb = new SandboxScope();
        using var client = new HttpClient(new Handler((req, _) => Task.FromResult(Text("<html>blocked</html>"))));
        await Assert.ThrowsAsync<IOException>(() => UpdateChecker.DownloadAsync(Release, Asset.Name,
            sb.TempDir, true, null, default, client));
        using var timed = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        using var waiting = new HttpClient(new Handler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Text("");
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateChecker.DownloadAsync(
            Release, Asset.Name, sb.TempDir, true, null, timed.Token, waiting));
        Assert.Empty(Directory.EnumerateFiles(sb.TempDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Metadata_RetriesTransientFailure_CancelsPendingRequests()
    {
        using var sb = new SandboxScope();
        int attempts = 0;
        using var client = new HttpClient(new Handler((req, _) =>
        {
            if (req.RequestUri!.Host != "api.github.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(++attempts == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Text(Metadata));
        }));
        var result = await UpdateChecker.CheckLatestAsync("1.4.0", httpClient: client);
        Assert.Equal(2, attempts);
        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            UpdateChecker.CheckLatestAsync("1.4.0", cancel.Token, client));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void Apply_RechecksHashAndRollsBackOnProcessStartFailure()
    {
        using var sb = new SandboxScope();
        string old = sb.PathInData("current.exe");
        string downloaded = Path.Combine(sb.TempDir, "new.exe");
        File.WriteAllText(old, "old");
        File.WriteAllBytes(downloaded, Payload);
        var package = new VerifiedUpdate(downloaded, Asset, "1.4.0", "test");
        string Apply(Action<string> start)
        {
            using var pending = UpdateInstaller.Stage(old, package, start);
            return pending.Complete(0)!;
        }
        Assert.Throws<IOException>(() => Apply(_ => throw new IOException("locked")));
        Assert.Equal("old", File.ReadAllText(old));
        File.WriteAllText(downloaded, "changed");
        Assert.Throws<InvalidDataException>(() => Apply(_ => Assert.Fail("Invalid payload")));
        Assert.Equal("old", File.ReadAllText(old));
        File.WriteAllBytes(downloaded, Payload);
        var previous = Apply(path => Assert.Equal(Payload, File.ReadAllBytes(path)));
        Assert.Equal("old", File.ReadAllText(previous));
        Assert.Equal(Payload, File.ReadAllBytes(old));
    }

    [Fact]
    public void Distribution_PreservesPackageFlavor_AndChecksAreOptIn()
    {
        Assert.Equal("JeffBox.exe", UpdateInstaller.AssetName("1.4.0", "FrameworkDependent", false));
        Assert.Equal("JeffBox-SelfContained.exe", UpdateInstaller.AssetName("1.4.0", "SelfContained", false));
        Assert.Equal("JeffBox-SelfContainedFast.exe", UpdateInstaller.AssetName("1.4.0", "SelfContainedFast", false));
        Assert.Equal("JeffBox-Setup-1.4.0.exe", UpdateInstaller.AssetName("1.4.0", "FrameworkDependent", true));
        Assert.False(new AppSettings().AutoCheckUpdates);
        Assert.True(new AppSettings().UseUpdateMirrors);
        var now = DateTime.UtcNow;
        Assert.True(MainWindow.UpdateCheckDue(null, now));
        Assert.True(MainWindow.UpdateCheckDue(now.AddHours(-24), now));
        Assert.False(MainWindow.UpdateCheckDue(now.AddHours(-23), now));
    }
}
