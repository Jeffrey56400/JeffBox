using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;

namespace JeffBox.Tests;

public sealed class PolishUpdateTests
{
    static readonly string Hash = new('a', 64);
    static HttpResponseMessage Response(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };
    static string Metadata(string tag) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        assets = new[] { new { name = "JeffBox.exe", size = 4000, digest = "sha256:" + Hash, id = 42 } }
    });
    sealed class Routes(Func<string, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            run(request.RequestUri!.Host, ct);
    }

    [Fact]
    public async Task StalledApiDoesNotBlockVerifiedReleaseMetadataForTwoTimeouts()
    {
        using var sb = new SandboxScope();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Routes(async (host, ct) =>
        {
            if (host == "api.github.com")
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally { stopped.TrySetResult(); }
            }
            if (host == "github.com") return Response($"{Hash}  JeffBox.exe\n{Hash}  JeffBox-Setup-1.4.0.exe\n");
            return Response(Metadata("v9.1.2"));
        }));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = await UpdateChecker.CheckLatestAsync("1.3.0", limit.Token, client);
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("1.4.0", result.LatestVersion);
        Assert.Equal("github.com", result.Source);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task DelayedApiOverridesABranchContainingDifferentData()
    {
        using var sb = new SandboxScope();
        var replied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Routes(async (host, ct) =>
        {
            if (host == "api.github.com")
            {
                await replied.Task.WaitAsync(ct);
                await Task.Delay(70, ct);
                return Response(Metadata("v1.4.0"));
            }
            if (host == "github.com") return new(HttpStatusCode.Forbidden);
            replied.TrySetResult();
            return Response(Metadata("v1.4.9"));
        }));
        var result = await UpdateChecker.CheckLatestAsync("1.4.0", httpClient: client, useMirrors: false);
        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("api.github.com", result.Source);
        Assert.Equal("1.4.0", result.LatestVersion);
    }

    [Fact]
    public void ManualReportOnlyCopiesFormattedResultsAndSwitchesLanguage()
    {
        using var sb = new SandboxScope();
        var feed = new ReleaseInfo("v1.4.0", "https://example.invalid/path?token=private", "hidden_name");
        var report = new RouteReport([new("github.com", 77, "P.Available", feed)], [], false);
        TestWindow.With((host, _) =>
        {
            var saved = AppClipboard.WriteOverride;
            var language = Loc.Lang;
            try
            {
                string? copied = null;
                AppClipboard.WriteOverride = text => copied = text;
                host.Set("_lastProbe", report);
                host.Set("_probeTime", new DateTime(2026, 12, 1, 13, 5, 0));
                host.Call("SwitchLanguage", "zh");
                host.Call("RenderProbe");
                Assert.Contains("清单可用", host.ProbeResult.Text);
                host.Call("SwitchLanguage", "en");
                Assert.Contains("Feeds", host.ProbeResult.Text);
                Assert.Null(copied);
                host.ProbeResult.Text = "typed-over-secret";
                host.CopyProbe.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(copied);
                Assert.Contains("77 ms", copied);
                Assert.Contains("github.com", copied);
                foreach (string key in new[] { "private", "https", "hidden_name", "typed-over-secret" })
                    Assert.DoesNotContain(key, copied);
            }
            finally { AppClipboard.WriteOverride = saved; host.Call("SwitchLanguage", language); }
        });
    }
}
