using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class SponsorBlockTests
{
    [Theory]
    [InlineData("music_offtopic", "music_offtopic")]
    [InlineData(" Outro, Sponsor , intro ", "intro,outro,sponsor")]
    [InlineData("sponsor,sponsor", "sponsor")]
    public void ValidCategoriesAreNormalizedAndSorted(string raw, string expected)
    {
        Assert.True(SponsorBlock.TryValidate(raw, out var normalized, out var error));
        Assert.Null(error);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("not_a_real_category")]
    [InlineData("music_offtopic,bogus")]
    public void InvalidCategoriesAreRejected(string? raw)
    {
        Assert.False(SponsorBlock.TryValidate(raw, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void OnlyYouTubeExtractorsEnableSponsorBlockAndProfileIsIsolated()
    {
        Assert.True(SponsorBlock.IsYouTubeExtractor("Youtube"));
        Assert.True(SponsorBlock.IsYouTubeExtractor("YoutubeMusic"));
        Assert.False(SponsorBlock.IsYouTubeExtractor("Soundcloud"));
        Assert.False(SponsorBlock.IsYouTubeExtractor(""));

        var plain = new AudioSelection(AudioFormat.Mp3);
        var trimmed = plain with { SponsorBlockCategories = "intro,music_offtopic" };
        Assert.Equal("mp3", plain.Profile);
        Assert.Equal("mp3-sb-intro+music_offtopic", trimmed.Profile);

        var args = YtDlpEngine.AudioArguments(trimmed, "%(title)s.%(ext)s", sponsorBlockCategories: "intro,music_offtopic");
        var idx = args.IndexOf("--sponsorblock-remove");
        Assert.True(idx >= 0);
        Assert.Equal("intro,music_offtopic", args[idx + 1]);
    }
}
