using MusicDownloader.Core;
using System.Text.Json;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class SearchTests
{
    [Theory]
    [InlineData("Daft Punk - One More Time", SearchProvider.YouTube, 10, "ytsearch10:Daft Punk - One More Time")]
    [InlineData("kizomba mix", SearchProvider.SoundCloud, 5, "scsearch5:kizomba mix")]
    [InlineData("trimmed", SearchProvider.YouTube, 0, "ytsearch1:trimmed")]
    [InlineData("capped", SearchProvider.SoundCloud, 999, "scsearch50:capped")]
    public void BuildsExpectedSearchTargetWithClampedLimit(string query, SearchProvider provider, int limit, string expected)
    {
        Assert.Equal(expected, YtDlpEngine.BuildSearchTarget(query, provider, limit));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsBlankSearchQueries(string query)
    {
        Assert.Throws<ArgumentException>(() => YtDlpEngine.BuildSearchTarget(query, SearchProvider.YouTube, 10));
    }

    [Fact]
    public void PreviewParsesDurationAndExistingThumbnailMetadata()
    {
        using var doc = JsonDocument.Parse("""{"id":"abc","title":"Sample","url":"https://example.com/abc","duration":3723.5,"thumbnail":"https://example.com/art.jpg"}""");
        var track = YtDlpEngine.Parse(doc.RootElement, "Group");
        Assert.Equal(3723.5, track.DurationSeconds);
        Assert.Equal("1:02:03", track.LengthDisplay);
        Assert.Equal("https://example.com/art.jpg", track.ThumbnailUrl);
    }

    [Fact]
    public void PreviewChoosesSmallestValidThumbnailAndLeavesUnknownLengthBlank()
    {
        using var doc = JsonDocument.Parse("""{"id":"abc","title":"Sample","url":"https://example.com/abc","thumbnails":[{"url":"file:///private","width":12},{"url":"https://example.com/large.jpg","width":640},{"url":"https://example.com/small.jpg","width":80}]}""");
        var track = YtDlpEngine.Parse(doc.RootElement, "Group");
        Assert.Null(track.DurationSeconds);
        Assert.Equal("", track.LengthDisplay);
        Assert.Equal("https://example.com/small.jpg", track.ThumbnailUrl);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("-5")]
    [InlineData("\"unknown\"")]
    public void InvalidOrMissingLengthAndThumbnailDoNotFailPreview(string value)
    {
        using var doc = JsonDocument.Parse("{\"duration\":" + value + ",\"thumbnail\":\"javascript:bad\"}");
        var track = YtDlpEngine.Parse(doc.RootElement, "");
        Assert.Null(track.DurationSeconds);
        Assert.Null(track.ThumbnailUrl);
    }
}
