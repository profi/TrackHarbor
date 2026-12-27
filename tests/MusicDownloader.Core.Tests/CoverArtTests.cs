using System.Diagnostics;
using System.Text.Json;
using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class CoverArtTests
{
    [Fact]
    public void OlderSettingsFileLoadsWithNewDefaults()
    {
        var root = Path.Combine(Path.GetTempPath(), "MusicDownloader-settings-" + Guid.NewGuid());
        try
        {
            var storage = new Storage(root);
            File.WriteAllText(Path.Combine(root, "settings.json"),
                """{ "EnginePath": "C:\\tools\\yt-dlp.exe", "Destination": "C:\\Music", "UseArchive": false }""");
            var settings = storage.Read<AppSettings>("settings.json");
            Assert.NotNull(settings);
            Assert.Equal("C:\\tools\\yt-dlp.exe", settings.EnginePath);
            Assert.False(settings.UseArchive);
            Assert.True(settings.EmbedCoverArt);
            Assert.Equal(AudioFormat.Mp3, settings.Format);
            Assert.Equal(AudioQuality.Best, settings.Quality);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FormatQualityAndArtChoicesSurviveARestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "MusicDownloader-settings-" + Guid.NewGuid());
        try
        {
            new Storage(root).Save("settings.json", new AppSettings { Format = AudioFormat.M4a, Quality = AudioQuality.Kbps192, EmbedCoverArt = false });
            var reloaded = new Storage(root).Read<AppSettings>("settings.json")!;
            Assert.Equal(AudioFormat.M4a, reloaded.Format);
            Assert.Equal(AudioQuality.Kbps192, reloaded.Quality);
            Assert.False(reloaded.EmbedCoverArt);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(AudioFormat.Mp3, true)]
    [InlineData(AudioFormat.M4a, true)]
    [InlineData(AudioFormat.Flac, true)]
    [InlineData(AudioFormat.Wav, false)]
    public void FixedFormatsDecideArtSupportWithoutLookingAtTheSource(AudioFormat format, bool expected) =>
        Assert.Equal(expected, new AudioSelection(format).CanEmbedArt("anything"));

    [Theory]
    [InlineData("mp3", true)]
    [InlineData("m4a", true)]
    [InlineData("mp4", true)]
    [InlineData("flac", true)]
    [InlineData("ogg", true)]
    [InlineData("opus", true)]
    [InlineData("mka", true)]
    [InlineData("MP3", true)]
    [InlineData(".m4a", true)]
    [InlineData("wav", false)]
    [InlineData("aac", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void BestEmbedsArtOnlyForSourcesThatCanHoldIt(string? extension, bool expected) =>
        Assert.Equal(expected, new AudioSelection(AudioFormat.Best).CanEmbedArt(extension));

    [Fact]
    public void ArtSettingIsNotPartOfAudioIdentity()
    {
        // The queue re-downloads a finished track when its AudioSelection changes, and archive
        // and history files are named from it. Toggling art must never alter either.
        Assert.Equal(new DownloadOptions("d", null, true, default, false).Audio, new DownloadOptions("d", null, true, default, true).Audio);
        Assert.Equal(default, new DownloadOptions("d", null, true, default, true).Audio);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task EngineEmbedsArtOnlyWhereItCanAndNeverFailsATrackOverIt()
    {
        var enginePath = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "yt-dlp.exe");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG")
            ?? @"C:\ffmpeg-8.0-essentials_build\ffmpeg-8.0-essentials_build\bin";
        Assert.True(File.Exists(enginePath), "Integration test requires the configured local yt-dlp.");
        var root = Path.Combine(Path.GetTempPath(), "MusicDownloader-art-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var wave = IntegrationAudio.MakeWave();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        string Page(string address, string image) => $"<html><head><meta property=\"og:title\" content=\"Art Probe\"><meta property=\"og:video\" content=\"{address}/tone.wav\"><meta property=\"og:image\" content=\"{address}/{image}\"></head></html>";
        await using var server = new LoopbackMediaServer((address, path) => path switch
        {
            "/with-art.html" => ("text/html", System.Text.Encoding.UTF8.GetBytes(Page(address, "art.png"))),
            "/broken-art.html" => ("text/html", System.Text.Encoding.UTF8.GetBytes(Page(address, "missing.png"))),
            "/tone.wav" => ("audio/wav", wave),
            "/art.png" => ("image/png", png),
            _ => ("", null)
        });
        var prefix = server.Prefix;
        try
        {
            var settings = new AppSettings { EnginePath = enginePath, FfmpegPath = ffmpeg };
            var engine = new YtDlpEngine(settings, new Storage(Path.Combine(root, "state")));
            async Task<(DownloadResult Result, string Folder)> Run(string page, AudioSelection audio, bool art, string name)
            {
                var folder = Path.Combine(root, name);
                var track = (await engine.PreviewAsync($"{prefix}/{page}", false, cancellation.Token)).Single();
                var result = await engine.DownloadAsync(track, new DownloadOptions(folder, null, false, audio, art), new Progress<EngineEvent>(), cancellation.Token);
                return (result, folder);
            }
            async Task<(int Pictures, string? Title)> Probe(string path)
            {
                var info = new ProcessStartInfo(Path.Combine(ffmpeg, "ffprobe.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-v", "error", "-show_entries", "stream=codec_type:stream_disposition=attached_pic:format_tags=title", "-of", "json", path }) info.ArgumentList.Add(a);
                using var process = Process.Start(info)!;
                var text = await process.StandardOutput.ReadToEndAsync(cancellation.Token);
                await process.WaitForExitAsync(cancellation.Token);
                using var json = JsonDocument.Parse(text);
                var pictures = json.RootElement.GetProperty("streams").EnumerateArray()
                    .Count(s => s.TryGetProperty("disposition", out var d) && d.GetProperty("attached_pic").GetInt32() == 1);
                string? title = json.RootElement.TryGetProperty("format", out var f) && f.TryGetProperty("tags", out var t) && t.TryGetProperty("title", out var v) ? v.GetString() : null;
                return (pictures, title);
            }
            void AssertNoStrayImages(string folder) => Assert.DoesNotContain(Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories),
                f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp");

            foreach (var format in new[] { AudioFormat.Mp3, AudioFormat.M4a, AudioFormat.Flac })
            {
                var (result, folder) = await Run("with-art.html", new(format), true, "art-" + format);
                Assert.True(result.State == "Completed", result.State + ": " + result.Detail);
                Assert.Contains("Cover art embedded", result.Detail);
                var (pictures, title) = await Probe(result.Path!);
                Assert.Equal(1, pictures);
                Assert.Equal("Art Probe", title);
                AssertNoStrayImages(folder);
            }

            foreach (var format in new[] { AudioFormat.Wav, AudioFormat.Best })
            {
                var (result, folder) = await Run("with-art.html", new(format), true, "noart-" + format);
                Assert.True(result.State == "Completed", result.State + ": " + result.Detail);
                Assert.Equal(".wav", Path.GetExtension(result.Path));
                Assert.Contains("No cover art was added", result.Detail);
                Assert.Equal(0, (await Probe(result.Path!)).Pictures);
                AssertNoStrayImages(folder);
            }

            var (broken, brokenFolder) = await Run("broken-art.html", new(AudioFormat.Mp3), true, "broken");
            Assert.True(broken.State == "Completed", broken.State + ": " + broken.Detail);
            Assert.Contains("No cover art was added", broken.Detail);
            Assert.Equal(0, (await Probe(broken.Path!)).Pictures);
            AssertNoStrayImages(brokenFolder);

            var (off, offFolder) = await Run("with-art.html", new(AudioFormat.Mp3), false, "off");
            Assert.True(off.State == "Completed", off.State + ": " + off.Detail);
            Assert.DoesNotContain("art", off.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, (await Probe(off.Path!)).Pictures);
            AssertNoStrayImages(offFolder);
        }
        finally
        {
            cancellation.Cancel(); Directory.Delete(root, true);
        }
    }

}

internal static class IntegrationAudio
{
    public static byte[] MakeWave()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const int rate = 22050, bytes = rate * 2;
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
        for (int i = 0; i < rate; i++) writer.Write((short)(Math.Sin(i * 2 * Math.PI * 440 / rate) * 2000));
        return stream.ToArray();
    }
}
