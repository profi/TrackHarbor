using System.Net;
using System.Net.Sockets;
using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

[Collection("Real media tools")]
public sealed class EngineIntegrationTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task RealEngineConvertsLocalAudioReportsFinalPathAndSkipsArchive()
    {
        var enginePath = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "yt-dlp.exe");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG")
            ?? @"C:\ffmpeg-8.0-essentials_build\ffmpeg-8.0-essentials_build\bin";
        Assert.True(File.Exists(enginePath), "Set TRACKHARBOR_TEST_YTDLP to the local yt-dlp executable.");
        Assert.True(File.Exists(Path.Combine(ffmpeg, "ffmpeg.exe")) && File.Exists(Path.Combine(ffmpeg, "ffprobe.exe")),
            "Set TRACKHARBOR_TEST_FFMPEG to the directory containing ffmpeg.exe and ffprobe.exe.");
        var root = Path.Combine(Path.GetTempPath(), "MusicDownloader-engine-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(240));
        var audio = MakeWave();
        var serving = Task.Run(async () =>
        {
            try
            {
                while (!cancellation.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var request = await reader.ReadLineAsync(cancellation.Token);
                    while (await reader.ReadLineAsync(cancellation.Token) is { Length: > 0 }) { }
                    if (request?.Contains("/forbidden.wav", StringComparison.Ordinal) == true)
                    {
                        await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), cancellation.Token);
                        continue;
                    }
                    var header = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\nContent-Length: {audio.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, cancellation.Token);
                    if (request?.StartsWith("HEAD") != true) await stream.WriteAsync(audio, cancellation.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or IOException) { }
        });
        try
        {
            var settings = new AppSettings { EnginePath = enginePath, FfmpegPath = ffmpeg };
            var storage = new Storage(Path.Combine(root, "state"));
            var engine = new YtDlpEngine(settings, storage);
            Assert.Equal(enginePath, await ToolDetection.FindAsync(ToolKind.YtDlp, enginePath, Path.Combine(root, "tools"), cancellation.Token));
            Assert.Equal(ffmpeg, await ToolDetection.FindAsync(ToolKind.Ffmpeg, ffmpeg, Path.Combine(root, "tools"), cancellation.Token));
            var url = $"http://127.0.0.1:{port}/integration-tone.wav";
            var preview = await engine.PreviewAsync(url, false, cancellation.Token);
            Assert.Single(preview);
            var track = preview[0];
            var options = new DownloadOptions(Path.Combine(root, "audio"), null, true);
            await new DownloadQueue(engine, new HistoryStore(storage)).RunAsync([track], options, false, cancellation.Token);
            var result = new DownloadResult(track.State, track.Detail, track.LocalPath);
            var history = new HistoryStore(new Storage(storage.Root));
            var historyRow = Assert.Single(history.Read(track.Title));
            Assert.Equal(url, historyRow.Url);
            Assert.Equal(result.Path, historyRow.Path);
            Assert.Equal("MP3", historyRow.Format);
            Assert.True(result.State == "Completed", result.State + ": " + result.Detail);
            Assert.True(File.Exists(result.Path));
            Assert.Equal(".mp3", Path.GetExtension(result.Path));
            // Verify metadata survives audio conversion and is embedded in the final MP3.
            var probeInfo = new System.Diagnostics.ProcessStartInfo(Path.Combine(ffmpeg, "ffprobe.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "-v", "error", "-show_entries", "format_tags=title", "-of", "json", result.Path! })
                probeInfo.ArgumentList.Add(argument);
            using (var probe = System.Diagnostics.Process.Start(probeInfo)!)
            {
                var probeOutput = probe.StandardOutput.ReadToEndAsync(cancellation.Token);
                var probeError = probe.StandardError.ReadToEndAsync(cancellation.Token);
                await probe.WaitForExitAsync(cancellation.Token);
                Assert.True(probe.ExitCode == 0, await probeError);
                using var tags = System.Text.Json.JsonDocument.Parse(await probeOutput);
                Assert.Equal(track.Title, tags.RootElement.GetProperty("format").GetProperty("tags").GetProperty("title").GetString());
            }
            Assert.True(storage.IsArchived(track));
            var again = await engine.DownloadAsync(track, options, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Skipped", again.State);
            Assert.Equal(result.Path, again.Path);

            var variants = new (AudioSelection Selection, string Extension)[]
            {
                (new(AudioFormat.Flac), ".flac"),
                (new(AudioFormat.Wav), ".wav"),
                (new(AudioFormat.Best), ".wav"),
                (new(AudioFormat.M4a, AudioQuality.Kbps192), ".m4a"),
                (new(AudioFormat.Mp3, AudioQuality.Kbps128), ".mp3")
            };
            var writtenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { result.Path! };
            foreach (var (selection, extension) in variants)
            {
                var variant = await engine.DownloadAsync(track, options with { Audio = selection }, new Progress<EngineEvent>(), cancellation.Token);
                Assert.True(variant.State == "Completed", variant.State + ": " + variant.Detail);
                Assert.Equal(extension, Path.GetExtension(variant.Path));
                Assert.True(writtenPaths.Add(variant.Path!));
            }
            Assert.All(writtenPaths, path => Assert.True(File.Exists(path)));

            var reopened = new Storage(storage.Root);
            var flac = options with { Audio = new(AudioFormat.Flac) };
            var repeatedFlac = await new YtDlpEngine(settings, reopened).DownloadAsync(track, flac, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Skipped", repeatedFlac.State);
            Assert.Equal(".flac", Path.GetExtension(repeatedFlac.Path));
            Assert.Equal(result.Path, reopened.Locate(track.Key));

            var interrupted = flac with { Filename = "interrupted", UseArchive = false };
            var stageKey = $"flac|{track.Key}\ninterrupted.%(ext)s";
            var stageId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(stageKey)))[..24];
            var stage = Path.Combine(options.Destination, ".trackharbor-partials", stageId);
            Directory.CreateDirectory(stage);
            File.WriteAllText(Path.Combine(stage, "interrupted.flac"), "unfinished conversion");
            var resumed = await engine.DownloadAsync(track, interrupted, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Completed", resumed.State);
            Assert.Equal("fLaC", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(resumed.Path!), 0, 4));

            File.Delete(result.Path!);
            var missing = await engine.DownloadAsync(track, options, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Missing file", missing.State);
            var retry = Assert.IsType<DownloadOptions>(history.Read(track.Title).Single().RedownloadOptions());
            Assert.False(retry.UseArchive);
            var retryTrack = new Track { Url = historyRow.Url, Title = historyRow.Title };
            await new DownloadQueue(engine, history).RunAsync([retryTrack], retry, false, cancellation.Token);
            Assert.Equal("Completed", retryTrack.State);
            Assert.True(File.Exists(retryTrack.LocalPath));
            Assert.True(settings.UseArchive);
            var archivedAgain = await engine.DownloadAsync(track, options, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Skipped", archivedAgain.State);
            Assert.True(history.Remove(historyRow.Id));
            Assert.True(File.Exists(retryTrack.LocalPath));

            Directory.CreateDirectory(options.Destination);
            var collisionPath = Path.Combine(options.Destination, "collision.mp3");
            File.WriteAllText(collisionPath, "existing unverified file");
            var collision = await engine.DownloadAsync(track, options with { UseArchive = false, Filename = "collision" }, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Skipped", collision.State);
            Assert.Null(collision.Path);
            Assert.Equal("existing unverified file", File.ReadAllText(collisionPath));

            var blocked = await engine.DownloadAsync(
                new Track { Url = $"http://127.0.0.1:{port}/forbidden.wav?token=private-value" },
                options, new Progress<EngineEvent>(), cancellation.Token);
            Assert.Equal("Failed", blocked.State);
            Assert.Contains("HTTP 403", blocked.Detail);
            Assert.Contains("Resolve source", blocked.Detail);
            Assert.Contains(await engine.VersionAsync(cancellation.Token), blocked.Detail);
            Assert.DoesNotContain("private-value", blocked.Detail);
        }
        finally
        {
            cancellation.Cancel(); listener.Stop(); await serving; Directory.Delete(root, true);
        }
    }
    private static byte[] MakeWave()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const int rate = 22050, bytes = rate * 2;
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
        for (int i = 0; i < rate; i++) writer.Write((short)(Math.Sin(i * 2 * Math.PI * 440 / rate) * 2000));
        return stream.ToArray();
    }
}
