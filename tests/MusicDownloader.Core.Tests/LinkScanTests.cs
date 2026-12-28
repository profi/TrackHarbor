using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class LinkScanTests
{
    [Theory]
    [InlineData("check this https://youtu.be/abc it's great", "https://youtu.be/abc")]
    [InlineData("Listen: https://youtu.be/abc.", "https://youtu.be/abc")]
    [InlineData("(https://youtu.be/abc)", "https://youtu.be/abc")]
    [InlineData("<https://youtu.be/abc>", "https://youtu.be/abc")]
    [InlineData("[Song](https://youtu.be/abc), nice", "https://youtu.be/abc")]
    [InlineData("[https://youtu.be/abc](https://youtu.be/abc)", "https://youtu.be/abc")]
    [InlineData("https://en.wikipedia.org/wiki/Song_(band)", "https://en.wikipedia.org/wiki/Song_(band)")]
    [InlineData("https://youtu.be/abcdefghi-_", "https://youtu.be/abcdefghi-_")]
    [InlineData("HTTPS://youtu.be/abc", "HTTPS://youtu.be/abc")]
    [InlineData("https://web.archive.org/web/2020/https://example.com/a.mp3", "https://web.archive.org/web/2020/https://example.com/a.mp3")]
    public void FindsLinkInsideText(string text, string expected) =>
        Assert.Equal([expected], LinkScan.Parse(text).Links);

    [Theory]
    [InlineData("https://youtu.be/a https://soundcloud.com/b/c")]
    [InlineData("https://youtu.be/a,https://soundcloud.com/b/c")]
    [InlineData("https://youtu.be/a\r\nhttps://soundcloud.com/b/c")]
    public void KeepsLinksFromDifferentServicesInOrder(string text) =>
        Assert.Equal(["https://youtu.be/a", "https://soundcloud.com/b/c"], LinkScan.Parse(text).Links);

    [Theory]
    [InlineData("https://youtu.be/a\nhttps://youtu.be/a")]
    [InlineData("https://youtu.be/a\nHTTPS://YOUTU.BE/a")]
    public void QueuesRepeatedLinkOnce(string text)
    {
        var scan = LinkScan.Parse(text);
        Assert.Equal(["https://youtu.be/a"], scan.Links);
        Assert.Equal(1, scan.DuplicateCount);
    }

    [Fact]
    public void KeepsDifferentVideoIdsAndPathCaseButFoldsWatchAlias()
    {
        var scan = LinkScan.Parse("https://youtu.be/a https://youtu.be/A https://youtube.com/watch?v=a https://youtube.com/watch?v=b");
        Assert.Equal(["https://youtu.be/a", "https://youtu.be/A", "https://youtube.com/watch?v=b"], scan.Links);
        Assert.Equal(1, scan.DuplicateCount);
    }

    [Theory]
    [InlineData("https://youtu.be/abc?si=share&utm_source=chat", "https://www.youtube.com/watch?v=abc")]
    [InlineData("https://www.youtube.com/watch?utm_campaign=x&v=abc&si=y", "https://youtube.com/watch?v=abc")]
    [InlineData("https://m.youtube.com/watch?v=abc&t=30", "https://youtu.be/abc?t=30&si=share")]
    [InlineData("https://youtu.be/abc?list=PL1&index=2", "https://www.youtube.com/watch?v=abc&list=PL1&index=2")]
    [InlineData("https://soundcloud.com/artist/track?utm_source=share&utm_medium=copy", "https://soundcloud.com/artist/track")]
    [InlineData("https://open.spotify.com/track/abc?utm_source=chat", "https://open.spotify.com/track/abc")]
    public void IgnoresKnownTrackingAndFoldsEquivalentWatchLinks(string first, string second)
    {
        var scan = LinkScan.Parse($"{first}\n{second}");
        Assert.Equal([first], scan.Links); // The first original URL is never rewritten.
        Assert.Equal(1, scan.DuplicateCount);
    }

    [Theory]
    [InlineData("https://youtu.be/abc", "https://www.youtube.com/watch?v=abc&list=PL1")]
    [InlineData("https://youtu.be/abc?t=30", "https://youtu.be/abc?t=60")]
    [InlineData("https://youtu.be/abc#t=30", "https://youtu.be/abc#t=60")]
    [InlineData("https://youtube.com/watch?v=abc&list=PL1&index=1", "https://youtube.com/watch?v=abc&list=PL1&index=2")]
    [InlineData("https://youtu.be/abc?mode=1", "https://youtube.com/watch?v=abc&mode=2")]
    [InlineData("https://example.com/audio?utm_source=a", "https://example.com/audio?utm_source=b")]
    [InlineData("https://notyoutube.com/watch?v=abc&si=a", "https://notyoutube.com/watch?v=abc&si=b")]
    [InlineData("https://soundcloud.com/artist/track?si=a", "https://soundcloud.com/artist/track?si=b")]
    [InlineData("https://soundcloud.com/artist/track?secret_token=a", "https://soundcloud.com/artist/track?secret_token=b")]
    [InlineData("https://youtu.be/abc", "https://youtube.com/watch?v=abc&v=def")]
    [InlineData("https://youtu.be/abc", "https://music.youtube.com/watch?v=abc")]
    [InlineData("https://youtu.be/abc", "https://youtu.be/abc/another")]
    [InlineData("https://youtu.be/abc", "https://youtu.be:8443/abc")]
    [InlineData("https://youtu.be/abc", "http://youtu.be/abc")]
    public void PreservesContentChangingOrUnknownUrlDifferences(string first, string second)
    {
        var scan = LinkScan.Parse($"{first}\n{second}");
        Assert.Equal([first, second], scan.Links);
        Assert.Equal(0, scan.DuplicateCount);
    }

    [Fact]
    public void ReportsLinesWithoutALink()
    {
        var scan = LinkScan.Parse("my list\r\n\r\none https://youtu.be/a\r\nhtps://typo.com/x\r\nhttps://");
        Assert.Equal(["https://youtu.be/a"], scan.Links);
        Assert.Equal(["my list", "htps://typo.com/x", "https://"], scan.LinesWithoutLinks);
    }

    [Theory]
    [InlineData(@"https://youtu.be/a\1:05\90", 65000, 90000L)]
    [InlineData(@"<https://youtu.be/a><1:05><1:30>", 65000, 90000L)]
    [InlineData(@"\<https://youtu.be/a>\<1:05>\<1:30>", 65000, 90000L)]
    [InlineData(@"https://youtu.be/a\\15.5", 0, 15500L)]
    [InlineData(@"https://youtu.be/a\25\", 25000, null)]
    public void ParsesPastedClipRanges(string line, long start, long? end)
    {
        var source = Assert.Single(LinkScan.Parse(line).Sources);
        Assert.Equal("https://youtu.be/a", source.Url);
        Assert.Equal(new ClipRange(start, end), source.Clip);
        Assert.Equal(line, source.ClipLine);
    }

    [Fact]
    public void KeepsDistinctRangesAndNeverDownloadsInvalidClipsAsFullTracks()
    {
        var scan = LinkScan.Parse("""
            https://youtu.be/a
            https://youtu.be/a\5\15
            <https://youtube.com/watch?v=a><0:05><0:15>
            https://youtu.be/a\6\16
            https://youtu.be/a\20\10
            <https://youtu.be/a><5>
            """);
        Assert.Equal(new ClipRange?[] { null, new(5000, 15000), new(6000, 16000) }, scan.Sources.Select(source => source.Clip));
        Assert.Equal(1, scan.DuplicateCount);
        Assert.Equal([@"https://youtu.be/a\20\10", "<https://youtu.be/a><5>"], scan.LinesWithoutLinks);
        Assert.Equal(2, scan.ClipErrors.Count);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=a", "YouTube")]
    [InlineData("https://music.youtube.com/watch?v=a", "YouTube")]
    [InlineData("https://youtu.be/a", "YouTube")]
    [InlineData("https://on.soundcloud.com/a", "SoundCloud")]
    [InlineData("https://artist.bandcamp.com/track/a", "Bandcamp")]
    [InlineData("https://x.com/a", "X")]
    [InlineData("https://www.netflix.com/a", "netflix.com")]
    [InlineData("https://notyoutube.com/a", "notyoutube.com")]
    public void NamesServiceOrFallsBackToHost(string url, string expected) =>
        Assert.Equal(expected, LinkScan.ServiceName(url));

    [Fact]
    public void SummarizesServicesMostCommonFirst() =>
        Assert.Equal("4 links: 2 YouTube, 1 SoundCloud, 1 example.com · 1 duplicate ignored · 1 line without a link",
            LinkScan.Parse("""
                https://soundcloud.com/a/b
                https://youtu.be/a
                https://youtu.be/b https://youtu.be/b
                https://example.com/a.mp3
                hello
                """).Summary);

    [Fact]
    public void SummarizesOneLink() =>
        Assert.Equal("1 link: 1 YouTube", LinkScan.Parse("https://youtu.be/a").Summary);

    [Theory]
    [InlineData("")]
    [InlineData("daft punk one more time")]
    public void HasNoSummaryWithoutLinks(string text) => Assert.Equal("", LinkScan.Parse(text).Summary);
}
