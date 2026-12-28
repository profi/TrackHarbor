using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "history-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private Storage Storage => new(root);
    private string Fixture(string name) { Directory.CreateDirectory(root); var path = Path.Combine(root, name); File.WriteAllText(path, "fixture"); return path; }

    [Fact]
    public void ImportsLegacyOnceWithNoInventedLinkOrDateAndDoesNotDeleteFiles()
    {
        var storage = Storage;
        var path = Fixture("Legacy set.mp3");
        storage.Save("history.json", new Dictionary<string, string> { ["youtube:abc"] = path, ["duplicate:abc"] = path });
        var first = new HistoryStore(storage);
        var entry = Assert.Single(first.Read());
        Assert.Equal("Legacy set", entry.Title);
        Assert.Equal("", entry.Url);
        Assert.Null(entry.CompletedAt);
        Assert.True(entry.FileExists);
        Assert.False(entry.CanDownloadAgain);
        Assert.True(first.Remove(entry.Id));
        Assert.Empty(new HistoryStore(storage).Read());
        Assert.True(File.Exists(path));
        Assert.Equal(2, storage.Read<Dictionary<string, string>>("history.json")!.Count);
    }

    [Fact]
    public void DownloadResultsAreSearchableNewestFirstAfterRestartAndCanBeRetriedOnlyWhenMissing()
    {
        var storage = Storage;
        var store = new HistoryStore(storage);
        var firstPath = Fixture("First.mp3");
        var secondPath = Fixture("Second.flac");
        var one = new Track { Title = "First", Url = "https://youtu.be/first", Id = "first", Extractor = "youtube" };
        var two = new Track { Title = "Second", Url = "https://soundcloud.com/example/second", Id = "second", Extractor = "soundcloud" };
        var firstAudio = new AudioSelection(AudioFormat.Mp3, AudioQuality.Kbps192, ClipRange.Create(1000, 5000));
        var firstOptions = new DownloadOptions(root, null, true, firstAudio, true, LyricsMode.SidecarLrc, "en");
        var secondOptions = new DownloadOptions(root, null, true, new AudioSelection(AudioFormat.Flac));
        var when = DateTimeOffset.Parse("2026-12-26T10:00:00Z");
        store.RecordCompleted(one, firstOptions, new("Completed", "Saved", firstPath), when);
        store.RecordCompleted(two, secondOptions, new("Completed", "Saved", secondPath), when.AddMinutes(1));
        store.RecordCompleted(two, secondOptions, new("Skipped", "Already present", secondPath), when.AddMinutes(2));
        var reopened = new HistoryStore(storage);
        Assert.Equal(["Second", "First"], reopened.Read().Select(e => e.Title));
        Assert.Equal("SoundCloud", Assert.Single(reopened.Read("soundcloud")).Service);
        var row = Assert.Single(reopened.Read("FIRST"));
        Assert.Equal("YouTube", row.Service);
        Assert.Equal(firstAudio, row.Audio);
        Assert.Equal(when, row.CompletedAt);
        Assert.True(row.CanDownloadAgain);
        Assert.NotNull(row.RedownloadOptions());
        File.Delete(firstPath);
        Assert.True(row.CanDownloadAgain);
        var retry = Assert.IsType<DownloadOptions>(row.RedownloadOptions());
        Assert.False(retry.UseArchive);
        Assert.Equal(firstOptions.Audio, retry.Audio);
        Assert.Equal(firstOptions.LyricsMode, retry.LyricsMode);
        Assert.Equal("First", retry.Filename);
        Assert.True(firstOptions.UseArchive);
    }

    [Fact]
    public void FirstCompletedDownloadDoesNotAlsoImportItsNewArchivePathAsLegacy()
    {
        var storage = Storage;
        var oldPath = Fixture("old.mp3");
        var newPath = Fixture("new.mp3");
        storage.Save("history.json", new Dictionary<string, string> { ["generic:old"] = oldPath, ["generic:new"] = newPath });
        var store = new HistoryStore(storage);
        store.RecordCompleted(new Track { Title = "New", Url = "https://example.com/new" }, new(root, null, true),
            new("Completed", "Saved", newPath), DateTimeOffset.UtcNow);
        Assert.Equal(2, store.Read().Count);
        Assert.Equal("https://example.com/new", Assert.Single(store.Read("new")).Url);
    }

    [Fact]
    public void ChapterPathsAreRecordedAndMissingChapterRetryUsesOriginalOptions()
    {
        var storage = Storage;
        var store = new HistoryStore(storage);
        var first = Fixture("01-first.mp3");
        var second = Fixture("02-second.mp3");
        var audio = new AudioSelection(AudioFormat.Mp3) with { SplitChapters = true };
        var options = new DownloadOptions(root, "recording", true, audio);
        store.RecordCompleted(new Track { Title = "Recording", Url = "https://example.com/recording" }, options,
            new("Completed", "Saved", first, [second]), DateTimeOffset.UtcNow);
        Assert.Equal(2, store.Read().Count);
        File.Delete(second);
        var retry = Assert.IsType<DownloadOptions>(Assert.Single(store.Read("02-second")).RedownloadOptions());
        Assert.Equal("recording", retry.Filename);
        Assert.Equal(root, retry.Destination);
        Assert.False(retry.UseArchive);
    }

    [Fact]
    public async Task FailedHistoryWriteDoesNotChangeSuccessfulDownloadState()
    {
        var path = Fixture("finished.mp3");
        var row = new Track { Url = "https://example.com/test", Selected = true };
        var queue = new DownloadQueue(new CompletedEngine(path), new BrokenHistory());
        await queue.RunAsync([row], new DownloadOptions(root, null, true), false, default);
        Assert.Equal("Completed", row.State);
        Assert.Contains("history could not be saved", row.Detail);
        Assert.Equal(path, row.LocalPath);
    }

    private sealed class CompletedEngine(string path) : IDownloadEngine
    {
        public Task<DownloadResult> DownloadAsync(Track track, DownloadOptions options, IProgress<EngineEvent> progress, CancellationToken token)
            => Task.FromResult(new DownloadResult("Completed", "Saved.", path));
    }
    private sealed class BrokenHistory : IDownloadHistory
    {
        public void RecordCompleted(Track track, DownloadOptions options, DownloadResult result, DateTimeOffset completedAt) => throw new IOException("test failure");
    }
}
