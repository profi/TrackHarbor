using System.Diagnostics;
using System.Globalization;
using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

[Collection("Real media tools")]
public sealed class ClipTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-clip-" + Guid.NewGuid());
    public ClipTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private sealed class FakeEngine : IDownloadEngine
    {
        public readonly List<AudioSelection> Selections = new();
        public Func<DownloadResult> Result = () => new("Completed", "OK");
        public Task<DownloadResult> DownloadAsync(Track track, DownloadOptions options, IProgress<EngineEvent> progress, CancellationToken token)
        { Selections.Add(options.Audio); return Task.FromResult(Result()); }
    }

    [Fact]
    public void RangeValidationExplainsWhatIsWrong()
    {
        Assert.Equal("The start time cannot be negative.", Assert.Throws<ArgumentException>(() => ClipRange.Create(-1, 5000)).Message);
        Assert.Equal("The end time must be after the start time.", Assert.Throws<ArgumentException>(() => ClipRange.Create(5000, 5000)).Message);
        Assert.Throws<ArgumentException>(() => ClipRange.Create(0, null));
        Assert.Equal("5000-end", ClipRange.Create(5000, null).Key);
        Assert.Equal("0-12000", ClipRange.Create(0, 12000).Key);
    }

    [Fact]
    public void TheSameTimeTypedDifferentWaysIsOneClip()
    {
        Assert.True(ClipRange.TryParseTime("65", out var seconds));
        Assert.True(ClipRange.TryParseTime("65.5", out var fractional));
        Assert.True(ClipRange.TryParseTime("1:05", out var minSec));
        Assert.True(ClipRange.TryParseTime(" 01:05.5 ", out var minSecFrac));
        Assert.True(ClipRange.TryParseTime("1:02:03", out var hourMinSec));
        Assert.True(ClipRange.TryParseTime("0:01:05.25", out var hourMinSecFrac));
        Assert.Equal(65000, seconds);
        Assert.Equal(65500, fractional);
        Assert.Equal(65000, minSec);
        Assert.Equal(65500, minSecFrac);
        Assert.Equal(3723000, hourMinSec);
        Assert.Equal(65250, hourMinSecFrac);

        Assert.False(ClipRange.TryParseTime("", out _));
        Assert.False(ClipRange.TryParseTime("   ", out _));
        Assert.False(ClipRange.TryParseTime(null, out _));
        Assert.False(ClipRange.TryParseTime("-3", out _));
        Assert.False(ClipRange.TryParseTime("-1:00", out _));
        Assert.False(ClipRange.TryParseTime("+5", out _));
        Assert.False(ClipRange.TryParseTime("1:75", out _));
        Assert.False(ClipRange.TryParseTime("1:60:00", out _));
        Assert.False(ClipRange.TryParseTime("1:00:60", out _));
        Assert.False(ClipRange.TryParseTime("1:2:3:4", out _));
        Assert.False(ClipRange.TryParseTime("1:05.2.3", out _));
        Assert.False(ClipRange.TryParseTime("soon", out _));
    }

    [Fact]
    public void ClipsHaveTheirOwnEqualityAndHistory()
    {
        var full = new AudioSelection(AudioFormat.Mp3);
        var clip = full with { Clip = ClipRange.Create(5000, 12000) };
        Assert.NotEqual(full, clip);
        Assert.Equal(clip, full with { Clip = ClipRange.Create(5000, 12000) });
        Assert.NotEqual(clip, full with { Clip = ClipRange.Create(5000, 13000) });
        Assert.Equal(default, full);

        // Remembering a clip must never make the full track look downloaded, or the reverse.
        var storage = new Storage(Path.Combine(root, "state"));
        var track = new Track { Extractor = "generic", Id = "mix" };
        var fullFile = Path.Combine(root, "full.mp3");
        var clipFile = Path.Combine(root, "clip.mp3");
        File.WriteAllText(fullFile, "x"); File.WriteAllText(clipFile, "x");
        storage.Remember(track, clip, clipFile);
        Assert.Null(storage.Locate(track, full));
        Assert.Equal(clipFile, storage.Locate(track, clip));
        Assert.Null(storage.Locate(track, full with { Clip = ClipRange.Create(5000, 13000) }));
        storage.Remember(track, full, fullFile);
        Assert.Equal(fullFile, storage.Locate(track, full));
        Assert.Equal(clipFile, storage.Locate(track, clip));
    }

    [Fact]
    public async Task ChangingTheRangeAllowsANewDownloadAndRetryReplaysTheClip()
    {
        var engine = new FakeEngine();
        var queue = new DownloadQueue(engine);
        var track = new Track { Id = "mix" };
        var full = new DownloadOptions(root, null, true);
        var clip = full with { Audio = new(AudioFormat.Mp3, AudioQuality.Best, ClipRange.Create(5000, 12000)) };
        var other = full with { Audio = new(AudioFormat.Mp3, AudioQuality.Best, ClipRange.Create(20000, 25000)) };
        await queue.RunAsync([track], full, false, default);
        await queue.RunAsync([track], full, false, default);   // unchanged: nothing to do
        await queue.RunAsync([track], clip, false, default);   // a clip is a different download
        await queue.RunAsync([track], other, false, default);  // so is a different clip
        Assert.Equal(new[] { full.Audio, clip.Audio, other.Audio }, engine.Selections);

        engine.Result = () => new("Failed", "Temporary failure");
        await queue.RunAsync([track], clip, false, default);
        engine.Result = () => new("Completed", "Retried");
        await queue.RunAsync([track], full, true, default);    // Retry must not fall back to the full track
        Assert.Equal(clip.Audio, engine.Selections[^1]);
    }

    [Fact]
    public async Task EachTrackUsesItsRangeAndUnconfiguredTracksUseTheQueueDefault()
    {
        var engine = new FakeEngine();
        var queue = new DownloadQueue(engine);
        var first = new Track { Clip = ClipRange.Create(5000, 15000) };
        var second = new Track { Clip = ClipRange.Create(25000, null) };
        var unconfigured = new Track();
        var queueDefault = ClipRange.Create(0, 10000);
        var options = new DownloadOptions(root, null, false, new(AudioFormat.M4a, Clip: queueDefault));
        await queue.RunAsync([first, second, unconfigured], options, false, default);
        Assert.Equal(new[] { first.Clip, second.Clip, queueDefault }, engine.Selections.Select(audio => audio.Clip));
        Assert.All(engine.Selections, audio => Assert.Equal(AudioFormat.M4a, audio.Format));

        await queue.RunAsync([first, second, unconfigured], options, false, default);
        Assert.Equal(3, engine.Selections.Count);
        first.Clip = ClipRange.Create(6000, 18000);
        await queue.RunAsync([first, second, unconfigured], options, false, default);
        Assert.Equal(4, engine.Selections.Count);
        Assert.Equal(first.Clip, engine.Selections[^1].Clip);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RealEngineSavesClipsWithoutConfusingThemWithTheFullTrack()
    {
        var enginePath = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "yt-dlp.exe");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG")
            ?? @"C:\ffmpeg-8.0-essentials_build\ffmpeg-8.0-essentials_build\bin";
        Assert.True(File.Exists(enginePath), "Integration test requires the configured local yt-dlp.");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(240));
        var wave = MakeWave(30);
        await using var server = new LoopbackMediaServer((address, path) => path switch
        {
            "/page.html" => ("text/html", System.Text.Encoding.UTF8.GetBytes($"<html><head><meta property=\"og:title\" content=\"Long Mix\"><meta property=\"og:video\" content=\"{address}/long.wav\"></head></html>")),
            "/long.wav" => ("audio/wav", wave),
            _ => ("", null)
        });
        var prefix = server.Prefix;
        var previousCulture = CultureInfo.DefaultThreadCurrentCulture;
        try
        {
            // A comma-decimal culture would turn "5.5" into "5,5" in the section argument if it were not invariant.
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var storage = new Storage(Path.Combine(root, "state"));
            var engine = new YtDlpEngine(new AppSettings { EnginePath = enginePath, FfmpegPath = ffmpeg }, storage);
            var track = (await engine.PreviewAsync($"{prefix}/page.html", false, cancellation.Token)).Single();
            var destination = Path.Combine(root, "audio");
            async Task<DownloadResult> Run(AudioSelection audio, IProgress<EngineEvent>? progress = null) =>
                await engine.DownloadAsync(track, new DownloadOptions(destination, null, true, audio), progress ?? new Progress<EngineEvent>(), cancellation.Token);
            async Task<double> Length(string file)
            {
                var info = new ProcessStartInfo(Path.Combine(ffmpeg, "ffprobe.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file }) info.ArgumentList.Add(a);
                using var process = Process.Start(info)!;
                var text = await process.StandardOutput.ReadToEndAsync(cancellation.Token);
                await process.WaitForExitAsync(cancellation.Token);
                return double.Parse(text.Trim(), CultureInfo.InvariantCulture);
            }

            var mp3 = new AudioSelection(AudioFormat.Mp3);
            var clip = mp3 with { Clip = ClipRange.Create(5500, 12000) };

            var first = await Run(clip);
            Assert.True(first.State == "Completed", first.State + ": " + first.Detail);
            Assert.Contains("part of track", first.Detail);
            Assert.InRange(await Length(first.Path!), 6.2, 6.9);
            Assert.Contains("[clip 0m05.5s-0m12s]", Path.GetFileName(first.Path));

            // The clip must not make the full track look downloaded.
            var full = await Run(mp3);
            Assert.True(full.State == "Completed", full.State + ": " + full.Detail);
            Assert.InRange(await Length(full.Path!), 29.5, 30.5);
            Assert.NotEqual(first.Path, full.Path);
            Assert.DoesNotContain("[clip", Path.GetFileName(full.Path));

            // The same clip again is skipped; a different one is not.
            Assert.Equal("Skipped", (await Run(clip)).State);
            var other = await Run(mp3 with { Clip = ClipRange.Create(20000, null) });
            Assert.True(other.State == "Completed", other.State + ": " + other.Detail);
            Assert.InRange(await Length(other.Path!), 9.5, 10.5);

            // Best audio keeps the source codec, so the cut is a stream copy; it still has to land close.
            var best = await Run(new AudioSelection(AudioFormat.Best, AudioQuality.Best, ClipRange.Create(10000, 15000)));
            Assert.True(best.State == "Completed", best.State + ": " + best.Detail);
            Assert.InRange(await Length(best.Path!), 4.5, 5.5);

            // Clips and the full track are recorded in the archive separately.
            var archive = File.ReadAllLines(storage.ArchivePath);
            Assert.Contains(archive, line => line.EndsWith(" long"));
            Assert.Contains(archive, line => line.EndsWith(" long@5500-12000"));

            // This fixture's extractor reports no duration, so the friendly "past the end" check cannot run
            // here (sites such as YouTube do report it). What matters is that it never silently succeeds.
            var past = await Run(mp3 with { Clip = ClipRange.Create(40000, 50000) });
            Assert.Equal("Failed", past.State);

            Assert.Empty(Directory.EnumerateFiles(destination, "*.part*", SearchOption.AllDirectories));
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentCulture = previousCulture;
            cancellation.Cancel();
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RealEngineCutsBeginningMiddleAndEndOfRecordingLongerThanAnHour()
    {
        var enginePath = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "yt-dlp.exe");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG")
            ?? @"C:\ffmpeg-8.0-essentials_build\ffmpeg-8.0-essentials_build\bin";
        Assert.True(File.Exists(enginePath), "Integration test requires the configured local yt-dlp.");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        // A 65-minute local, silent PCM fixture. No external media is downloaded.
        var wave = MakeWave(65 * 60, 8000, silence: true);
        await using var server = new LoopbackMediaServer((address, path) => path switch
        {
            "/page.html" => ("text/html", System.Text.Encoding.UTF8.GetBytes($"<html><head><meta property=\"og:title\" content=\"Long recording\"><meta property=\"og:video\" content=\"{address}/long.wav\"></head></html>")),
            "/long.wav" => ("audio/wav", wave),
            _ => ("", null)
        });
        var engine = new YtDlpEngine(new AppSettings { EnginePath = enginePath, FfmpegPath = ffmpeg }, new Storage(Path.Combine(root, "state")));
        var track = (await engine.PreviewAsync(server.Prefix + "/page.html", false, cancellation.Token)).Single();
        foreach (var startSeconds in new[] { 5, 1950, 3890 })
        {
            var clip = ClipRange.Create(startSeconds * 1000, (startSeconds + 5) * 1000);
            var audio = new AudioSelection(AudioFormat.Mp3) with { Clip = clip };
            var result = await engine.DownloadAsync(track, new DownloadOptions(Path.Combine(root, "audio"), null, true, audio), new Progress<EngineEvent>(), cancellation.Token);
            Assert.True(result.State == "Completed", $"Clip at {startSeconds}s: {result.State}: {result.Detail}");
            var info = new ProcessStartInfo(Path.Combine(ffmpeg, "ffprobe.exe")) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", result.Path! }) info.ArgumentList.Add(arg);
            using var probe = Process.Start(info)!;
            var output = probe.StandardOutput.ReadToEndAsync(cancellation.Token);
            var errors = probe.StandardError.ReadToEndAsync(cancellation.Token);
            await probe.WaitForExitAsync(cancellation.Token);
            Assert.True(probe.ExitCode == 0, await errors);
            var seconds = double.Parse((await output).Trim(), CultureInfo.InvariantCulture);
            Assert.True(Math.Abs(seconds - 5) <= 1, $"Clip at {startSeconds}s: expected 5 seconds, got {seconds:F3}.");
        }
    }

    private static byte[] MakeWave(int seconds, int rate = 22050, bool silence = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var bytes = rate * 2 * seconds;
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
        if (silence) stream.SetLength(44L + bytes);
        else for (int i = 0; i < rate * seconds; i++) writer.Write((short)(Math.Sin(i * 2 * Math.PI * (440 + i / rate * 20) / rate) * 2000));
        return stream.ToArray();
    }
}
