using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class ChapterSplitTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-chapters-" + Guid.NewGuid());
    public ChapterSplitTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void SplitChaptersCreatesDistinctProfileAndHistoryKey()
    {
        var single = new AudioSelection(AudioFormat.Mp3);
        var split = single with { SplitChapters = true };
        Assert.NotEqual(single, split);
        Assert.Equal("mp3", single.Profile);
        Assert.Equal("mp3-chapters", split.Profile);
        var track = new Track { Extractor = "youtube", Id = "mix123" };
        Assert.NotEqual(single.HistoryKey(track), split.HistoryKey(track));
    }

    [Fact]
    public void PlaylistExporterIncludesMainAndAdditionalChapterPathsInOrder()
    {
        var ch1 = Path.Combine(root, "Mix - 01 - Intro.mp3");
        var ch2 = Path.Combine(root, "Mix - 02 - Drop.mp3");
        var ch3 = Path.Combine(root, "Mix - 03 - Outro.mp3");
        File.WriteAllText(ch1, "a");
        File.WriteAllText(ch2, "b");
        File.WriteAllText(ch3, "c");

        var track = new Track
        {
            Title = "Mix",
            State = "Completed",
            LocalPath = ch1,
            AdditionalPaths = [ch2, ch3]
        };

        var playlist = Path.Combine(root, "chapters.m3u8");
        Assert.Equal(0, PlaylistExporter.Export(playlist, [track]));
        var lines = File.ReadAllLines(playlist);
        Assert.Equal(
            [
                "#EXTM3U",
                "#EXTINF:-1,Mix - 01 - Intro", ch1,
                "#EXTINF:-1,Mix - 02 - Drop", ch2,
                "#EXTINF:-1,Mix - 03 - Outro", ch3
            ],
            lines);
    }
}
