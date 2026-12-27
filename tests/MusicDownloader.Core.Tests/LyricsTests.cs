using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class LyricsTests
{
    [Theory]
    [InlineData("en,.*", "en,.*")]
    [InlineData(" en,es ", "en,es")]
    [InlineData("", "en,.*")]
    [InlineData(null, "en,.*")]
    public void ValidLanguagesAreAccepted(string? raw, string expected)
    {
        Assert.True(LyricsHelper.TryValidateLanguages(raw, out var normalized, out var error));
        Assert.Null(error);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("en es")]
    [InlineData("en;rm -rf")]
    public void InvalidLanguagesAreRejected(string raw)
    {
        Assert.False(LyricsHelper.TryValidateLanguages(raw, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void LyricsArgsMatchSelectedModeAndSkipDuringChapterSplit()
    {
        var sidecar = YtDlpEngine.AudioArguments(new(AudioFormat.Mp3), "t.%(ext)s", lyricsMode: LyricsMode.SidecarLrc, lyricsLanguages: "en,es");
        Assert.Contains("--write-subs", sidecar);
        Assert.Contains("--write-auto-subs", sidecar);
        Assert.Contains("--sub-format", sidecar);
        Assert.Contains("en,es", sidecar);

        var embed = YtDlpEngine.AudioArguments(new(AudioFormat.Mp3), "t.%(ext)s", lyricsMode: LyricsMode.EmbedIfSupported, lyricsLanguages: "en");
        Assert.Contains("--embed-subs", embed);
        Assert.DoesNotContain("--write-subs", embed);

        var split = YtDlpEngine.AudioArguments(new(AudioFormat.Mp3), "t.%(ext)s", splitChapters: true, lyricsMode: LyricsMode.SidecarLrc);
        Assert.DoesNotContain("--write-subs", split);
    }
}
