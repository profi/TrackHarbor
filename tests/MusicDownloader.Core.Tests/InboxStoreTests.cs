using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class InboxStoreTests : IDisposable
{
    private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"TrackHarbor-{Guid.NewGuid():N}.db");

    [Fact]
    public void ReopenPreservesInsertionOrderAndOriginalLinks()
    {
        var now = DateTimeOffset.UtcNow;
        InboxCapture[] captures =
        [
            new(Guid.NewGuid(), "https://www.youtube.com/watch?v=abc&list=PL123&index=4&t=13s", now, "Track"),
            new(Guid.NewGuid(), "https://soundcloud.com/artist/track", now.AddMinutes(-1)),
            new(Guid.NewGuid(), "https://example.com/album?track=%2B%2f#details", now)
        ];

        Assert.Equal(3, new InboxStore(databasePath).Save(captures));
        var reopened = new InboxStore(databasePath);
        Assert.Equal(captures, reopened.Read());
        Assert.Equal(0, reopened.Save([captures[0]]));
        Assert.True(reopened.Remove(captures[1].RequestId));
        Assert.Equal(new[] { captures[0], captures[2] }, new InboxStore(databasePath).Read());
    }

    [Fact]
    public void NewRequestForExistingUrlDoesNotReplaceItAndEditsKeepOrder()
    {
        var now = DateTimeOffset.UtcNow;
        var first = new InboxCapture(Guid.NewGuid(), "https://example.com/track?a=1", now, "Original");
        var second = new InboxCapture(Guid.NewGuid(), "https://example.com/track?a=2", now);
        Assert.Equal(2, new InboxStore(databasePath).Save([first, second]));

        var reopened = new InboxStore(databasePath);
        Assert.Equal(0, reopened.Save([first with { RequestId = Guid.NewGuid(), Title = "Different" }]));
        Assert.False(reopened.EditUrl(first.RequestId, second.Url));
        Assert.True(reopened.EditUrl(first.RequestId, "https://example.com/fixed"));
        Assert.Equal(new[] { first with { Url = "https://example.com/fixed", Title = null }, second }, reopened.Read());
    }

    [Fact]
    public void InvalidCaptureRollsBackTheBatch()
    {
        var store = new InboxStore(databasePath);
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<ArgumentException>(() => store.Save([
            new(Guid.NewGuid(), "https://example.com/track", now),
            new(Guid.NewGuid(), "file:///C:/music/track.mp3", now)
        ]));
        Assert.Empty(store.Read());
    }

    public void Dispose() => File.Delete(databasePath);
}
