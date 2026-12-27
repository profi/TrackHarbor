using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class EngineUpdateTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-update-" + Guid.NewGuid());
    public EngineUpdateTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task UpdateAsyncFailsCleanlyWhenToolPathIsInvalid()
    {
        var settings = new AppSettings { EnginePath = Path.Combine(root, "missing-yt-dlp.exe"), FfmpegPath = root };
        var engine = new YtDlpEngine(settings, new Storage(Path.Combine(root, "state")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.UpdateAsync(CancellationToken.None));
    }

    [Fact]
    public void EngineUpdateResultCarriesStatusMessageAndVersion()
    {
        var result = new EngineUpdateResult("Updated", "yt-dlp updated to 2026.12.20.", "2026.12.20");
        Assert.Equal("Updated", result.Status);
        Assert.Equal("2026.12.20", result.Version);
    }
}
