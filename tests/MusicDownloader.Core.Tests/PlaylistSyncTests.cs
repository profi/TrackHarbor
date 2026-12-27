using Microsoft.Data.Sqlite;
using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class PlaylistSyncTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-sync-" + Guid.NewGuid());
    public PlaylistSyncTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void DurationFilterBuildsExpectedExpressionAndValidatesBounds()
    {
        Assert.True(DurationFilter.TryBuildExpression(0, 0, out var empty, out _));
        Assert.Null(empty);

        Assert.True(DurationFilter.TryBuildExpression(30, 0, out var minOnly, out _));
        Assert.Equal("duration >= 30", minOnly);

        Assert.True(DurationFilter.TryBuildExpression(0, 600, out var maxOnly, out _));
        Assert.Equal("duration <= 600", maxOnly);

        Assert.True(DurationFilter.TryBuildExpression(30, 600, out var both, out _));
        Assert.Equal("duration >= 30 & duration <= 600", both);

        Assert.False(DurationFilter.TryBuildExpression(120, 60, out _, out var err));
        Assert.False(string.IsNullOrWhiteSpace(err));

        Assert.True(DurationFilter.Matches(100, 30, 600));
        Assert.True(DurationFilter.Matches(null, 30, 600));
        Assert.False(DurationFilter.Matches(10, 30, 600));
        Assert.False(DurationFilter.Matches(900, 30, 600));
    }

    [Fact]
    public void LegacyInboxDatabaseMigratesAndPersistsWatchState()
    {
        var dbPath = Path.Combine(root, "inbox.db");
        var id = Guid.NewGuid();
        var when = DateTimeOffset.UtcNow;
        using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=false"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE inbox (
                    position INTEGER PRIMARY KEY,
                    request_id TEXT NOT NULL UNIQUE,
                    url TEXT NOT NULL,
                    title TEXT,
                    captured_at TEXT NOT NULL
                );
                INSERT INTO inbox (request_id, url, title, captured_at) VALUES ($id, 'https://example.com/list', 'Old Playlist', $at);
                """;
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            cmd.Parameters.AddWithValue("$at", when.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }

        var store = new InboxStore(dbPath);
        var entries = store.Read();
        var entry = Assert.Single(entries);
        Assert.False(entry.IsWatched);
        Assert.Null(entry.LastCheckedAt);

        Assert.True(store.SetWatched(id, true));
        var checkedAt = when.AddMinutes(5);
        Assert.True(store.MarkChecked(id, checkedAt));

        var updated = Assert.Single(store.Read());
        Assert.True(updated.IsWatched);
        Assert.Equal(checkedAt, updated.LastCheckedAt);
    }

    private static Track TrackRow(string id, string title = "Track") => new()
        { Id = id, Extractor = "generic", Title = title, Url = "https://example.com/" + id };

    private InboxStore WatchedStore(out InboxCapture entry)
    {
        var store = new InboxStore(Path.Combine(root, "inbox.db"));
        var id = Guid.NewGuid();
        store.Save([new(id, "https://example.com/playlist", DateTimeOffset.UtcNow)]);
        store.SetWatched(id, true);
        entry = Assert.Single(store.Read());
        return store;
    }

    [Fact]
    public async Task InitialCheckBaselinesExistingTracksAndLaterNewTracksAppearOnlyOnce()
    {
        var store = WatchedStore(out var entry);
        var watcher = new PlaylistWatcher(store);
        var old = TrackRow("old");
        var placeholder = TrackRow("");
        IReadOnlyList<Track> rows = [old, placeholder];
        var queued = new List<Track>();
        Task<(bool, IReadOnlyList<Track>)> Inspect(string _, CancellationToken __) => Task.FromResult((true, rows));
        WatchQueueCommit Queue(IReadOnlyList<Track> found) { queued.AddRange(found); return new(found.Select(t => t.Key).ToArray(), found.Count); }
        var initial = await watcher.CheckAsync(entry, Inspect, _ => false, Queue, default);
        Assert.True(initial.Succeeded);
        Assert.Equal(1, initial.BaselineCount);
        Assert.Empty(queued);
        Assert.Single(store.ReadSeen(entry.RequestId));
        var current = Assert.Single(store.Read());
        Assert.True(current.WatchInitialized);
        rows = [old, TrackRow("new"), TrackRow("new")];
        Assert.Equal(1, (await watcher.CheckAsync(current, Inspect, _ => false, Queue, default)).AddedCount);
        Assert.False(Assert.Single(queued).Selected);
        Assert.Equal(0, (await watcher.CheckAsync(current, Inspect, _ => false, Queue, default)).AddedCount);
        Assert.Equal(2, store.ReadSeen(entry.RequestId).Count);
    }

    [Fact]
    public async Task FiltersArchiveAndTitleAndDoesNotMarkFailedOrUnsavedChecksSeen()
    {
        var store = WatchedStore(out var entry);
        var watcher = new PlaylistWatcher(store);
        Assert.True(store.CompleteWatchCheck(entry.RequestId, entry.Url, [], DateTimeOffset.UtcNow));
        store.SetTitleFilter(entry.RequestId, "urban");
        IReadOnlyList<Track> rows = [TrackRow("one", "Urban mix"), TrackRow("two", "Other"), TrackRow("three", "URBAN dance")];
        Task<(bool, IReadOnlyList<Track>)> Inspect(string _, CancellationToken __) => Task.FromResult((true, rows));
        var failed = await watcher.CheckAsync(entry, (_, _) => throw new InvalidOperationException("private-url-token"), _ => false, _ => new([], 0), default);
        Assert.False(failed.Succeeded);
        Assert.Empty(store.ReadSeen(entry.RequestId));
        Assert.DoesNotContain("private-url-token", Assert.Single(store.Read()).LastError!);
        var notSaved = await watcher.CheckAsync(entry, Inspect, t => t.Id == "three", _ => new([], 0), default);
        Assert.False(notSaved.Succeeded);
        Assert.Empty(store.ReadSeen(entry.RequestId));
        var success = await watcher.CheckAsync(entry, Inspect, t => t.Id == "three", found =>
        {
            Assert.Equal("one", Assert.Single(found).Id);
            return new(found.Select(t => t.Key).ToArray(), found.Count);
        }, default);
        Assert.True(success.Succeeded);
        Assert.Equal(1, success.AddedCount);
        Assert.Equal(["generic:one"], store.ReadSeen(entry.RequestId));
        Assert.Null(Assert.Single(store.Read()).LastError);
    }

    [Fact]
    public void EditAndRemoveClearSeenAndRejectStaleCheckResults()
    {
        var store = WatchedStore(out var entry);
        Assert.True(store.CompleteWatchCheck(entry.RequestId, entry.Url, ["generic:old"], DateTimeOffset.UtcNow));
        Assert.True(store.EditUrl(entry.RequestId, "https://example.com/replacement"));
        Assert.Empty(store.ReadSeen(entry.RequestId));
        Assert.False(Assert.Single(store.Read()).WatchInitialized);
        Assert.False(store.CompleteWatchCheck(entry.RequestId, entry.Url, ["generic:stale"], DateTimeOffset.UtcNow));
        Assert.True(store.CompleteWatchCheck(entry.RequestId, "https://example.com/replacement", ["generic:new"], DateTimeOffset.UtcNow));
        Assert.True(store.Remove(entry.RequestId));
        Assert.Empty(store.ReadSeen(entry.RequestId));
    }

    [Fact]
    public void TimerWaitsForTheSelectedIntervalIncludingAfterFailedAttempts()
    {
        var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
        var entry = new InboxCapture(Guid.NewGuid(), "https://example.com/playlist", now, IsWatched: true);
        Assert.False(PlaylistWatcher.IsDue(entry, WatchInterval.Off, now));
        Assert.True(PlaylistWatcher.IsDue(entry, WatchInterval.Hourly, now));
        var recent = entry with { LastCheckedAt = now.AddDays(-2), LastAttemptAt = now.AddMinutes(-30) };
        Assert.False(PlaylistWatcher.IsDue(recent, WatchInterval.Hourly, now));
        Assert.True(PlaylistWatcher.IsDue(recent, WatchInterval.Hourly, now.AddMinutes(31)));
        Assert.False(PlaylistWatcher.IsDue(recent, WatchInterval.Daily, now.AddHours(6)));
        Assert.False(PlaylistWatcher.IsDue(entry with { IsWatched = false }, WatchInterval.Hourly, now));
    }

    [Fact]
    public async Task OverlappingChecksAreRejectedAndCancellationDoesNotMarkTracksSeen()
    {
        var store = WatchedStore(out var entry);
        var watcher = new PlaylistWatcher(store);
        using var cancel = new CancellationTokenSource();
        var waiting = watcher.CheckAsync(entry, async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return (true, (IReadOnlyList<Track>)[TrackRow("never")]);
        }, _ => false, _ => throw new InvalidOperationException(), cancel.Token);
        var overlap = await watcher.CheckAsync(entry, (_, _) => throw new InvalidOperationException(), _ => false, _ => new([], 0), default);
        Assert.False(overlap.Succeeded);
        Assert.Contains("already running", overlap.Error);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Empty(store.ReadSeen(entry.RequestId));
        Assert.False(Assert.Single(store.Read()).WatchInitialized);
    }
}
