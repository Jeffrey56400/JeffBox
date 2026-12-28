using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using TodoApp.Services;

namespace JeffBox.Tests;

public class HealthRouteTests
{
    static readonly string Digest = new string('a', 64);
    sealed class Network(bool stale = false) : HttpMessageHandler
    {
        public readonly System.Collections.Concurrent.ConcurrentBag<string> Hosts = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var host = req.RequestUri!.Host;
            Hosts.Add(host);
            HttpResponseMessage response = new(HttpStatusCode.OK);
            if (req.Headers.Range is { } range)
            {
                var requested = Assert.Single(range.Ranges);
                Assert.Equal(1, requested.From); Assert.Equal(1024, requested.To);
                if (host == "ghfast.top") throw new HttpRequestException("sensitive path ?token=private");
                if (host == "gh-proxy.com") response.Content = new StringContent("<html>gateway</html>");
                else if (host == "github.com")
                {
                    byte[] bytes = new byte[5000]; bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
                    response.Content = new ByteArrayContent(bytes);
                }
                else
                {
                    byte[] bytes = new byte[1024]; bytes[0] = (byte)'Z';
                    response.StatusCode = HttpStatusCode.PartialContent;
                    response.Content = new ByteArrayContent(bytes);
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, 1024, 5000);
                }
            }
            else if (host == "github.com")
                response.Content = new StringContent(Digest + "  JeffBox.exe\n" + Digest + "  JeffBox-Setup-1.4.0.exe\n");
            else
                response.Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = stale && host == "cdn.jsdelivr.net" ? "v1.3.0" : "v1.4.0",
                    assets = new[] { new { name = "JeffBox.exe", size = 5000, id = 137, digest = "sha256:" + Digest } }
                }));
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task NoMirrorsOrPayloadWithoutOptIn()
    {
        using var handler = new Network();
        using var client = new HttpClient(handler);
        var result = await UpdateChecker.ProbeRoutesAsync(false, false, default, client);
        Assert.Equal(3, handler.Hosts.Count);
        Assert.All(result.Feeds, f => Assert.True(f.Ok));
        Assert.Empty(result.Downloads);
        Assert.DoesNotContain(handler.Hosts, h => h.Contains("jsdelivr") || h.Contains("ghfast") || h.Contains("gh-proxy"));
        var second = await UpdateChecker.ProbeRoutesAsync(false, true, default, client);
        Assert.Equal(2, second.Downloads.Length);
        Assert.True(second.Downloads[1].Ranges);
        Assert.False(second.Downloads[0].Ranges);
    }

    [Fact]
    public async Task FailuresAreIsolatedAndDoNotExposeRawDetails()
    {
        using var client = new HttpClient(new Network(true));
        var result = await UpdateChecker.ProbeRoutesAsync(true, true, default, client);
        Assert.Equal(5, result.Feeds.Length);
        Assert.True(result.Differs);
        Assert.Equal(4, result.Downloads.Length);
        Assert.False(result.Downloads[2].Ok);
        Assert.False(result.Downloads[3].Ok);
        Assert.Equal(2, result.Downloads.Count(r => r.Ok));
        Assert.DoesNotContain("token", result.ToString());
        Assert.DoesNotContain("https", result.ToString());
    }

    [Fact]
    public async Task CancellationDoesNotStartTraffic()
    {
        using var handler = new Network();
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateChecker.ProbeRoutesAsync(true, true, new(true), client));
        Assert.Empty(handler.Hosts);
    }
}
