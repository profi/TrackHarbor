using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class ToolInstallerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "th-tool-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Fixture = "fake binary; never executed"u8.ToArray();
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ToolPackage Package(string? hash = null) => new(ToolKind.YtDlp, "2026.12.12", "yt-dlp.exe",
        new("https://github.com/test/asset"), null, hash ?? Hash(Fixture), "small", 1024);
    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> response) => new(new Handler(response));
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(response(request)); }
    }
    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    [Fact]
    public async Task InstallsVerifiedAssetWithoutOverwritingPreviousVersion()
    {
        using var client = Client(_ => Bytes(Fixture));
        var old = Path.Combine(root, "ytdlp", "2026.12.12", "yt-dlp.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllText(old, "previous");
        var installer = new ToolInstaller(root, client, (_, path, _) => Task.FromResult(File.Exists(path)));
        var installed = await installer.InstallAsync(Package(), null, default);
        Assert.NotEqual(old, installed);
        Assert.Equal(Fixture, File.ReadAllBytes(installed));
        Assert.Equal("previous", File.ReadAllText(old));
        Assert.Empty(Directory.GetDirectories(root, ".stage-*"));
    }

    [Fact]
    public async Task HashMismatchNeverRunsToolAndCleansStage()
    {
        using var client = Client(_ => Bytes(Fixture));
        var installer = new ToolInstaller(root, client, (_, _, _) => throw new Exception("must not execute"));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Package(new string('0', 64)), null, default));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task FailedProbeDoesNotPromoteStagedFiles()
    {
        using var client = Client(_ => Bytes(Fixture));
        var installer = new ToolInstaller(root, client, (_, _, _) => Task.FromResult(false));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Package(), null, default));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task RejectsUntrustedRedirect()
    {
        using var client = Client(_ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://evil.invalid/file") } });
        var installer = new ToolInstaller(root, client, (_, _, _) => throw new Exception("must not execute"));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Package(), null, default));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task CancellationDoesNotPromote()
    {
        using var client = Client(_ => Bytes(Fixture));
        using var cts = new CancellationTokenSource();
        var installer = new ToolInstaller(root, client, (_, _, _) => { cts.Cancel(); return Task.FromResult(true); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(Package(), null, cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task CancellationDuringTransferPreservesExistingToolAndCleansStage()
    {
        var old = Path.Combine(root, "ytdlp", "older", "yt-dlp.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllText(old, "existing working tool fixture");
        var payload = new byte[200_000];
        using var client = Client(_ => Bytes(payload));
        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress(bytes =>
        {
            Assert.InRange(bytes, 1, payload.Length - 1);
            cts.Cancel();
        });
        var installer = new ToolInstaller(root, client, (_, _, _) => throw new Exception("must not execute"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(Package(Hash(payload)) with { Limit = payload.Length }, progress, cts.Token));
        Assert.Equal("existing working tool fixture", File.ReadAllText(old));
        Assert.Equal([old], Directory.GetFiles(root, "yt-dlp.exe", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(root, ".stage-*"));
    }

    private sealed class InlineProgress(Action<long> action) : IProgress<long>
    {
        public void Report(long value) => action(value);
    }

    [Fact]
    public void ChecksumsMatchExactAssetName()
    {
        var hash = Hash(Fixture).ToLowerInvariant();
        Assert.Equal(hash, ToolInstaller.ParseChecksum($"{hash}  yt-dlp.exe\n{new string('a',64)}  yt-dlp_arm64.exe", "yt-dlp.exe"));
        Assert.Equal(hash, ToolInstaller.ParseChecksum($"{hash}  /build/target/deno.zip", "deno.zip"));
        Assert.Throws<InvalidDataException>(() => ToolInstaller.ParseChecksum($"{hash}  other.exe", "yt-dlp.exe"));
        Assert.Throws<InvalidDataException>(() => ToolInstaller.ParseChecksum($"{hash}  yt-dlp.exe\n{new string('a',64)}  yt-dlp.exe", "yt-dlp.exe"));
    }

    [Fact]
    public void ZipTraversalRejected()
    {
        Directory.CreateDirectory(root);
        var archive = Path.Combine(root, "evil.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("../outside.exe").Open())) writer.Write("malicious");
        var target = Path.Combine(root, "payload");
        Directory.CreateDirectory(target);
        Assert.Throws<InvalidDataException>(() => ToolInstaller.Extract(archive, target, default));
        Assert.False(File.Exists(Path.Combine(root, "outside.exe")));
    }
    [Theory]
    [InlineData("NUL.txt")]
    [InlineData("bin/COM1.exe")]
    [InlineData("bin/COM\u00b9.exe")]
    [InlineData("bin/LPT\u00b3.txt")]
    [InlineData("bin/file:stream")]
    [InlineData("bin/folder. /evil.exe")]
    public void RejectUnsafeWindowsZipNames(string name)
    {
        Directory.CreateDirectory(root);
        var archive = Path.Combine(root, "evil.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("fixture");
        var target = Path.Combine(root, "payload");
        Directory.CreateDirectory(target);
        Assert.Throws<InvalidDataException>(() => ToolInstaller.Extract(archive, target, default));
    }

    [Fact]
    public async Task VerifiedZipPromotesBothExecutablesAndNotice()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "ffmpeg/bin/ffmpeg.exe", "ffmpeg/bin/ffprobe.exe", "ffmpeg/LICENSE" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("verified fixture");
            }
        }
        var bytes = buffer.ToArray();
        var package = new ToolPackage(ToolKind.Ffmpeg, "test", "ffmpeg.zip", new("https://github.com/test/asset"), null, Hash(bytes), "small", 10_000);
        using var client = Client(_ => Bytes(bytes));
        var installer = new ToolInstaller(root, client, (_, path, _) => Task.FromResult(File.Exists(Path.Combine(path, "ffmpeg.exe")) && File.Exists(Path.Combine(path, "ffprobe.exe"))));
        var destination = await installer.InstallAsync(package, null, default);
        Assert.True(File.Exists(Path.Combine(destination, "ffmpeg.exe")));
        Assert.True(File.Exists(Path.Combine(destination, "ffprobe.exe")));
        Assert.True(File.Exists(Path.Combine(destination, "..", "LICENSE")));
        Assert.Empty(Directory.GetDirectories(root, ".stage-*"));
    }

    [Fact]
    public async Task PublisherManifestDisagreementStopsBeforeArtifactTransfer()
    {
        var package = Package() with { Checksum = new Uri("https://github.com/test/checksum") };
        var requests = 0;
        using var client = Client(_ => { requests++; return Bytes(System.Text.Encoding.ASCII.GetBytes(new string('0', 64) + "  yt-dlp.exe")); });
        var installer = new ToolInstaller(root, client, (_, _, _) => throw new Exception("must not execute"));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(package, null, default));
        Assert.Equal(1, requests);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
