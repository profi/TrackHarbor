using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class QueueStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "queue-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private Storage Storage => new(root);
    private static Track Row(string id, string state = "Ready", bool selected = true) => new()
    { Url = "https://example.com/" + id, Id = id, Title = id, Extractor = "generic", State = state, Selected = selected };

    [Fact]
    public void RestoresOrderSelectionAndLastAudioWithoutStartingWork()
    {
        var storage = Storage;
        var completed = Row("finished", "Completed", false);
        completed.LocalPath = Path.Combine(root, "finished.mp3");
        completed.DurationSeconds = 300.5;
        completed.ThumbnailUrl = "https://example.com/art.jpg";
        File.WriteAllText(completed.LocalPath, "test fixture");
        completed.AdditionalPaths = [completed.LocalPath];
        completed.LastAudioSelection = new AudioSelection(AudioFormat.Mp3, AudioQuality.Kbps192, ClipRange.Create(5000, 12000),
            true, "music_offtopic", new AudioProcessing(true, -16, 2));
        var interrupted = Row("interrupted", "Downloading");
        interrupted.Clip = ClipRange.Create(15000, null);
        interrupted.Progress = 42;
        var failed = Row("failed", "Failed");
        failed.Detail = "Safe error message";
        var placeholder = new Track { Title = "Unavailable entry", State = "Failed", Selected = false };
        using (var store = new QueueStore(storage)) Assert.True(store.Save([completed, interrupted, failed, placeholder]));
        using var reopened = new QueueStore(storage);
        var result = reopened.Restore();
        Assert.Equal("Restored 4 items from your last session.", result.Notice);
        Assert.Equal(["finished", "interrupted", "failed", "Unavailable entry"], result.Tracks.Select(t => t.Title));
        Assert.False(result.Tracks[0].Selected);
        Assert.Equal(completed.LastAudioSelection, result.Tracks[0].LastAudioSelection);
        Assert.Equal(completed.LocalPath, result.Tracks[0].LocalPath);
        Assert.Equal(completed.AdditionalPaths, result.Tracks[0].AdditionalPaths);
        Assert.Equal(completed.DurationSeconds, result.Tracks[0].DurationSeconds);
        Assert.Equal(completed.ThumbnailUrl, result.Tracks[0].ThumbnailUrl);
        Assert.Equal("Completed", result.Tracks[0].State);
        Assert.Equal(100, result.Tracks[0].Progress);
        Assert.Equal("Ready", result.Tracks[1].State);
        Assert.Equal(interrupted.Clip, result.Tracks[1].Clip);
        Assert.Null(result.Tracks[0].Clip);
        Assert.Equal(0, result.Tracks[1].Progress);
        Assert.Equal("Failed", result.Tracks[2].State);
        Assert.Equal(failed.Detail, result.Tracks[2].Detail);
        Assert.False(result.Tracks[3].Selected);
    }

    [Fact]
    public void MissingCompletedFileIsReportedButUnresolvedSkipRemainsSkipped()
    {
        var storage = Storage;
        using var store = new QueueStore(storage);
        var gone = Row("gone", "Completed");
        gone.LocalPath = Path.Combine(root, "gone.mp3");
        var skipped = Row("skip", "Skipped");
        var collection = Row("collection", "Collection - expand", false);
        collection.IsCollection = true;
        Assert.True(store.Save([gone, skipped, collection]));
        var rows = store.Restore().Tracks;
        Assert.Equal("Missing file", rows[0].State);
        Assert.Equal("Skipped", rows[1].State);
        Assert.Equal("Collection - expand", rows[2].State);
        Assert.True(rows[2].IsCollection);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{\"Version\":42,\"Rows\":[]}")]
    [InlineData("{\"Version\":1,\"Rows\":[null]}")]
    public void BadFileIsPreservedAndQueueRemainsUsable(string bad)
    {
        var storage = Storage;
        var path = Path.Combine(root, "queue.json");
        File.WriteAllText(path, bad);
        using var store = new QueueStore(storage);
        var result = store.Restore();
        Assert.Empty(result.Tracks);
        Assert.Contains("unreadable", result.Notice);
        Assert.Equal(bad, File.ReadAllText(path + ".bad"));
        Assert.True(store.Save([Row("new")]));
        Assert.Single(store.Restore().Tracks);
    }

    [Fact]
    public void SecondWindowCannotOverwriteQueueAndOwnershipCanBeReacquired()
    {
        var storage = Storage;
        using (var first = new QueueStore(storage))
        {
            Assert.True(first.CanSave);
            Assert.True(first.Save([Row("original")]));
            using var second = new QueueStore(storage);
            Assert.False(second.CanSave);
            Assert.False(second.Save([Row("other")]));
            Assert.Empty(second.Restore().Tracks);
            Assert.Equal("original", Assert.Single(first.Restore().Tracks).Id);
        }
        using var reopened = new QueueStore(storage);
        Assert.True(reopened.CanSave);
        Assert.Equal("original", Assert.Single(reopened.Restore().Tracks).Id);
    }
}
