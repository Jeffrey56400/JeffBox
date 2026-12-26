using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using TodoApp.Services;

namespace JeffBox.Tests;

public class OfflinePackageTests
{
    const string Fast = "JeffBox-SelfContainedFast.exe";
    const string Package = "JeffBox-SelfContainedFast.zip";
    static readonly byte[] Payload = "MZ-test-payload"u8.ToArray();
    static ReleaseAsset Asset(string name, byte[] data) => new(name, Convert.ToHexString(SHA256.HashData(data)), data.Length);

    sealed class Client(Func<string, byte[]> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body(Path.GetFileName(message.RequestUri!.AbsolutePath)))
            });
    }

    static byte[] Pack(string name, bool extra)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            using (var entry = zip.CreateEntry(name).Open()) entry.Write(Payload);
            if (extra) zip.CreateEntry("second.exe");
        }
        return memory.ToArray();
    }

    [Fact]
    public void Checksums_AcceptOnlyTheDesignatedFastPackage()
    {
        var hash = Asset(Fast, Payload).Sha256;
        var result = UpdateChecker.ParseChecksums($"{hash} JeffBox.exe\n{hash} {Package}\n{hash} Other.zip", "v1.4.0");
        Assert.Contains(result!.Assets, x => x.Name == Package);
        Assert.DoesNotContain(result.Assets, x => x.Name == "Other.zip");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task FastDownload_VerifiesOuterAndInnerData_AndRejectsOtherEntries(bool wrongHash, bool extra, bool traversal)
    {
        using var sb = new SandboxScope();
        var zip = Pack(traversal ? "../JeffBox-SelfContainedFast.exe" : Fast, extra);
        var expected = Asset(Fast, wrongHash ? "MZ-not-approved"u8.ToArray() : Payload);
        var release = new UpdateCheckResult(UpdateStatus.UpdateAvailable, "1.3.0", "1.4.0")
            { Assets = [expected, Asset(Package, zip)] };
        var requests = new List<string>();
        using var http = new HttpClient(new Client(name => { requests.Add(name); return zip; }));
        Task<VerifiedUpdate> Download() => UpdateChecker.DownloadAsync(release, Fast, sb.TempDir, false, null, default, http);
        if (wrongHash || extra || traversal)
        {
            await Assert.ThrowsAnyAsync<InvalidDataException>(Download);
            Assert.Empty(Directory.GetFiles(sb.TempDir, "*.exe", SearchOption.AllDirectories));
        }
        else
        {
            var file = await Download();
            Assert.Equal(expected, file.Asset);
            Assert.Equal(Payload, File.ReadAllBytes(file.Path));
            Assert.Equal(Fast, Path.GetFileName(file.Path));
        }
        Assert.Equal([Package], requests);
    }

    [Fact]
    public async Task FastDownload_WhenArchiveIsUnreachableFallsBackToVerifiedBinary()
    {
        using var sb = new SandboxScope();
        var release = new UpdateCheckResult(UpdateStatus.UpdateAvailable, "1.3.0", "1.4.0")
            { Assets = [Asset(Fast, Payload), Asset(Package, Pack(Fast, false))] };
        using var http = new HttpClient(new Client(name => name == Package ? throw new HttpRequestException("unavailable") : Payload));
        var file = await UpdateChecker.DownloadAsync(release, Fast, sb.TempDir, false, null, default, http);
        Assert.Equal(Payload, File.ReadAllBytes(file.Path));
    }

    [Fact]
    public async Task FastDownload_WithoutArchiveUsesFullExecutable()
    {
        using var sb = new SandboxScope();
        var release = new UpdateCheckResult(UpdateStatus.UpdateAvailable, "1.3.0", "1.4.0")
            { Assets = [Asset(Fast, Payload)] };
        using var http = new HttpClient(new Client(name => { Assert.Equal(Fast, name); return Payload; }));
        var file = await UpdateChecker.DownloadAsync(release, Fast, sb.TempDir, false, null, default, http);
        Assert.Equal(Payload, File.ReadAllBytes(file.Path));
    }
}
