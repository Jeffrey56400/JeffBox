using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TodoApp.Services;

namespace JeffBox.Tests;

public class PhoneBridgeTests
{
    static HttpRequestMessage Request(PhoneBridge bridge, string path, string body, string name = "sample.txt", string? pin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, bridge.Address + path) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(path == "prepare" ? "" : body)) };
        request.Headers.Add("Origin", bridge.Address.TrimEnd('/'));
        request.Headers.Add("X-JeffBox-Code", pin ?? bridge.Code);
        request.Headers.Add("X-JeffBox-Size", Encoding.UTF8.GetByteCount(body).ToString());
        request.Headers.Add("X-JeffBox-Name", Uri.EscapeDataString(name));
        return request;
    }
    static HttpClient Client() => new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };
    [Fact]
    public async Task LocalReceiveRequiresCodeApprovalAndNeverReplacesNames()
    {
        using var sb = new SandboxScope();
        using var server = new PhoneBridge(IPAddress.Loopback);
        using var client = Client();
        int requests = 0;
        var session = server.ServeAsync(null, null, sb.DataDir, (r, _) => Task.FromResult(++requests == 2));
        var page = await client.GetStringAsync(server.Address);
        Assert.DoesNotContain(server.Code, page);
        var refusal = await client.SendAsync(Request(server, "prepare", "test", pin: "invalid"));
        Assert.Equal(HttpStatusCode.Forbidden, refusal.StatusCode);
        Assert.Equal(0, requests);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(server, "prepare", "test"))).StatusCode);
        Assert.Empty(Directory.GetFiles(sb.DataDir));
        File.WriteAllText(sb.PathInData("sample.txt"), "original");
        var permission = await client.SendAsync(Request(server, "prepare", "hello 你好"));
        Assert.True(permission.IsSuccessStatusCode);
        Assert.Single(Directory.GetFiles(sb.DataDir));
        string token = await permission.Content.ReadAsStringAsync();
        using var upload = Request(server, "put", "hello 你好");
        upload.Headers.Add("X-JeffBox-Token", token);
        var ok = await client.SendAsync(upload);
        Assert.True(ok.IsSuccessStatusCode);
        var result = await session.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.False(result.Download);
        Assert.Equal("original", File.ReadAllText(sb.PathInData("sample.txt")));
        Assert.Equal("hello 你好", File.ReadAllText(result.SavedPath!));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task SendOnlyTheSelectedPayloadAndClose()
    {
        using var sb = new SandboxScope();
        using var server = new PhoneBridge(IPAddress.Loopback);
        using var client = Client();
        string text = "test transmission";
        var session = server.ServeAsync(null, Encoding.UTF8.GetBytes(text), null, (request, _) => Task.FromResult(request.Download));
        using var cross = Request(server, "get", "");
        cross.Headers.Remove("Origin"); cross.Headers.Add("Origin", "https://other.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(cross)).StatusCode);
        var res = await client.SendAsync(Request(server, "get", ""));
        Assert.Equal(text, await res.Content.ReadAsStringAsync());
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True((await session).Download);
        await Assert.ThrowsAnyAsync<HttpRequestException>(async () => { using var unused = await client.GetAsync(server.Address); });
    }

    [Theory]
    [InlineData("../bad.txt")]
    [InlineData(@"C:\bad.pdf")]
    [InlineData("test.cmd")]
    [InlineData("bad.exe")]
    [InlineData("LPT1.txt")]
    [InlineData("hidden\u202E.txt")]
    public void RejectUnusableFileNames(string name)
    {
        Assert.Null(PhoneBridge.UploadName(Uri.EscapeDataString(name)));
    }
    [Fact]
    public async Task BrowserPreconnectionsDoNotBlockAnActiveClient()
    {
        using var sb = new SandboxScope();
        using var server = new PhoneBridge(IPAddress.Loopback);
        using var client = Client();
        var send = server.ServeAsync(null, "message"u8.ToArray(), null, (r, _) => Task.FromResult(true));
        var port = new Uri(server.Address).Port;
        using var spare1 = new System.Net.Sockets.TcpClient();
        using var spare2 = new System.Net.Sockets.TcpClient();
        await spare1.ConnectAsync(IPAddress.Loopback, port);
        await spare2.ConnectAsync(IPAddress.Loopback, port);
        var res = await client.SendAsync(Request(server, "get", "")).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("message", await res.Content.ReadAsStringAsync());
        Assert.True((await send).Download);
    }

    [Fact]
    public async Task ExpiryStopsListenerAndRequiresPrivateInterfaces()
    {
        using var sb = new SandboxScope();
        Assert.False(PhoneBridge.Private(IPAddress.Any));
        Assert.False(PhoneBridge.Private(IPAddress.Parse("8.8.8.8")));
        Assert.True(PhoneBridge.Private(IPAddress.Parse("192.168.1.9")));
        using var server = new PhoneBridge(IPAddress.Loopback, TimeSpan.FromMilliseconds(110));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.ServeAsync(null, null, sb.DataDir, (_, _) => Task.FromResult(false)));
    }
}
