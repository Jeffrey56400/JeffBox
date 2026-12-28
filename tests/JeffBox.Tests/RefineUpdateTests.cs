using System.Net;
using System.Net.Http;
using TodoApp.Services;
using static JeffBox.Tests.RefineBaselineTests;

namespace JeffBox.Tests;

public class RefineUpdateTests
{
    [Fact]
    public async Task DirectDownloadStallFallsThroughWhenTheFeedWasOnlyReachableViaCdn()
    {
        using var sb = new SandboxScope();
        byte[] content = "MZ-checked-test-payload"u8.ToArray();
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
        var release = new UpdateCheckResult(UpdateStatus.UpdateAvailable, "1.3.0", "1.4.0")
        {
            Source = "cdn.jsdelivr.net",
            Assets = [new ReleaseAsset("JeffBox.exe", digest, content.Length, 42)]
        };
        var hits = new List<string>();
        using var client = new HttpClient(new SimulatedRoutes(async (host, token) =>
        {
            hits.Add(host);
            if (host is "api.github.com" or "github.com") await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var trace = new UpdateDiagnostics();
        var updated = await UpdateChecker.DownloadAsync(release, "JeffBox.exe", sb.TempDir, true, null, limit.Token, client, trace);
        Assert.Equal(["github.com", "api.github.com", "gh-proxy.com"], hits);
        Assert.Equal(content, System.IO.File.ReadAllBytes(updated.Path));
        Assert.Equal(2, trace.Snapshot().Count(e => e.Error == "Timeout"));
        Assert.Contains(trace.Snapshot(), e => e.Stage == RouteStage.Verify);
    }

    static HttpResponseMessage Json(string tag, char hash = 'a') =>
        new(HttpStatusCode.OK) { Content = new StringContent(Feed(tag, hash)) };

    [Theory]
    [InlineData("v1.4.1", 'a')]
    [InlineData("v1.4.0", 'f')]
    public async Task ConflictingMirrorsCannotOfferAnUnconfirmedDownload(string secondTag, char hash)
    {
        using var sb = new SandboxScope();
        using var client = new HttpClient(new SimulatedRoutes((host, ct) => Task.FromResult(host switch
        {
            "cdn.jsdelivr.net" => Json("v1.4.0"),
            "fastly.jsdelivr.net" => Json(secondTag, hash),
            _ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        })));
        var trace = new UpdateDiagnostics();
        var result = await UpdateChecker.CheckLatestAsync("1.3.0", httpClient: client, useMirrors: true, diagnostics: trace);
        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.Equal(UpdateChecker.ConflictingFeeds, result.ErrorMessage);
        Assert.Empty(result.Assets);
        Assert.Contains(trace.Snapshot(), r => r.Stage == RouteStage.Conflict);
        Assert.DoesNotContain(trace.Snapshot(), r => r.Stage == RouteStage.Chosen);
    }

    [Fact]
    public async Task ASettledOriginOverridesConflictingReplicasAndClearsPendingStatus()
    {
        using var sb = new SandboxScope();
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new SimulatedRoutes(async (host, ct) =>
        {
            if (host == "api.github.com")
            {
                await secondReady.Task.WaitAsync(ct);
                await Task.Delay(90, ct);
                return Json("v1.4.0");
            }
            if (host == "cdn.jsdelivr.net") return Json("v1.6.0");
            if (host == "fastly.jsdelivr.net") { secondReady.TrySetResult(); return Json("v1.5.0"); }
            return new(HttpStatusCode.Forbidden);
        }));
        var trace = new UpdateDiagnostics();
        var result = await UpdateChecker.CheckLatestAsync("1.4.0", httpClient: client, diagnostics: trace);
        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("api.github.com", result.Source);
        Assert.Contains(trace.Snapshot(), r => r.Stage == RouteStage.Alternate);
        Assert.Contains(trace.Snapshot(), r => r.Stage == RouteStage.Chosen);
    }

    [Fact]
    public async Task ExplicitCancelWinsAfterAnAlternateArrives()
    {
        using var sb = new SandboxScope();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var trace = new UpdateDiagnostics();
        trace.Changed += () => { if (trace.Snapshot().Any(r => r.Stage == RouteStage.Alternate)) cts.Cancel(); };
        using var client = new HttpClient(new SimulatedRoutes(async (host, ct) =>
        {
            if (host == "cdn.jsdelivr.net") return Json("v1.4.0");
            await Task.Delay(Timeout.Infinite, ct);
            return new(HttpStatusCode.Forbidden);
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateChecker.CheckLatestAsync("1.3.0", cts.Token, client, diagnostics: trace));
        Assert.Contains(trace.Snapshot(), r => r.Stage == RouteStage.Alternate);
        Assert.DoesNotContain(trace.Snapshot(), r => r.Stage == RouteStage.Chosen);
    }
}
