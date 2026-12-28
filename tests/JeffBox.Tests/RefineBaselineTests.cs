using System.Net;
using System.Net.Http;
using System.Text.Json;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class RefineBaselineTests
{
    internal static string Feed(string tag, char digest = 'b') => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        assets = new[] { new { name = "JeffBox.exe", size = 5000, id = 42, digest = "sha256:" + new string(digest, 64) } }
    });

    internal sealed class SimulatedRoutes(Func<string, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            send(request.RequestUri!.Host, ct);
    }

    [Fact]
    public async Task HealthyMirrorsDoNotWaitThroughTwoUnavailableOriginTimeouts()
    {
        using var sb = new SandboxScope();
        using var client = new HttpClient(new SimulatedRoutes(async (host, ct) =>
        {
            if (!host.EndsWith(".jsdelivr.net", StringComparison.Ordinal)) await Task.Delay(Timeout.Infinite, ct);
            return new(HttpStatusCode.OK) { Content = new StringContent(Feed("v1.4.0")) };
        }));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        var result = await UpdateChecker.CheckLatestAsync("1.3.0", limit.Token, client, useMirrors: true);
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("1.4.0", result.LatestVersion);
        Assert.EndsWith(".jsdelivr.net", result.Source);
    }

    [Fact]
    public void TimePlanFindsTheLongTaskBeforeTheBreak()
    {
        var morning = new DateTime(2027, 1, 4, 9, 0, 0);
        var hours = new WorkHours { Open = 540, Close = 660, Split = true, Pause = 600, Resume = 630 };
        var small = new TodoItem { Text = "short", DueAt = morning.AddMinutes(115), EstimatedMinutes = 25 };
        var large = new TodoItem { Text = "long", DueAt = morning.AddMinutes(120), EstimatedMinutes = 60 };
        var plan = WeekProposal.Create([small, large], [small.Id, large.Id], hours, morning);
        Assert.True(plan.Feasible);
        Assert.Equal(morning, plan.Rows.Single(r => r.Id == large.Id).Start);
        Assert.Equal(morning.AddMinutes(90), plan.Rows.Single(r => r.Id == small.Id).Start);
        Assert.Null(large.PlannedStart);
        Assert.Null(small.PlannedStart);
    }

    [Fact]
    public void OneInsertionBeforeLineElevenIsOneChangeInEitherDirection()
    {
        var rows = Enumerable.Range(1, 100).Select(n => "Line " + n).ToArray();
        var original = string.Join("\r\n", rows);
        var changed = string.Join("\n", rows.Take(10).Append("Inserted once").Concat(rows.Skip(10)));
        var added = Assert.Single(FilePreview.Differences(original, changed));
        var removed = Assert.Single(FilePreview.Differences(changed, original));
        Assert.Equal(11, added.Row);
        Assert.Equal(0, added.BeforeLength);
        Assert.Equal(0, removed.AfterLength);
        Assert.Equal("Inserted once", changed.Substring(added.To, added.AfterLength));
        Assert.Equal(removed.From, added.To);
    }
}
