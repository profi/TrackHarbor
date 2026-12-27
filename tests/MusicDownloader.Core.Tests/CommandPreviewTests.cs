using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class CommandPreviewTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-preview-" + Guid.NewGuid());
    public CommandPreviewTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void PreviewRedactsCookieFileAndIncludesExpectedFlags()
    {
        var cookieFile = Path.Combine(root, "secret-cookies.txt");
        File.WriteAllText(cookieFile, "secret");
        var settings = new AppSettings
        {
            EnginePath = @"C:\tools\yt-dlp.exe",
            FfmpegPath = @"C:\tools\ffmpeg",
            AuthMode = AuthMode.CookieFile,
            CookieFilePath = cookieFile,
            CleanMetadata = true,
            LimitRate = "2M"
        };
        var engine = new YtDlpEngine(settings, new Storage(Path.Combine(root, "state")));
        var track = new Track { Url = "https://www.youtube.com/watch?v=abc", Id = "abc", Title = "Demo" };
        var cmd = engine.PreviewCommand(track, new DownloadOptions(root, null, true, new(AudioFormat.Mp3)));

        Assert.Contains("--cookies <redacted>", cmd);
        Assert.DoesNotContain("secret-cookies.txt", cmd);
        Assert.Contains("--limit-rate 2M", cmd);
        Assert.Contains("--replace-in-metadata", cmd);
        Assert.Contains("https://www.youtube.com/watch?v=abc", cmd);
    }
}
