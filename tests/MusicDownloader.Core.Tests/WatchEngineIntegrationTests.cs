using System.Text;
using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

[Collection("Real media tools")]
public sealed class WatchEngineIntegrationTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task RealLocalFeedBaselinesAddsNewTrackOnceAndDoesNotMarkFailedCheck()
    {
        var executable = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG");
        Assert.True(File.Exists(executable), "Set TRACKHARBOR_TEST_YTDLP to an existing tool.");
        Assert.True(Directory.Exists(ffmpeg), "Set TRACKHARBOR_TEST_FFMPEG to an existing tool directory.");
        var root = Path.Combine(Path.GetTempPath(), "watch-feed-" + Guid.NewGuid().ToString("N"));
        var storage = new Storage(root);
        var engine = new YtDlpEngine(new AppSettings { EnginePath = executable!, FfmpegPath = ffmpeg! }, storage);
        var count = 2;
        var failed = 0;
        await using var server = new LoopbackMediaServer((prefix, path) =>
        {
            if (Volatile.Read(ref failed) != 0) return ("text/plain", null);
            if (path == "/feed.xml")
                return ("application/rss+xml", Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Local feed</title><link>{prefix}/feed.xml</link><description>Fixture</description><item><title>No flat identity</title><guid isPermaLink=\"false\">fixture</guid><enclosure url=\"{prefix}/track-1.wav\" length=\"44\" type=\"audio/wav\" /></item></channel></rss>"));
            if (path != "/collection.html") return ("text/plain", null);
            var items = string.Concat(Enumerable.Range(1, Volatile.Read(ref count)).Select(i =>
                $"<audio controls src=\"{prefix}/track-{i}.wav\"></audio>"));
            return ("text/html", Encoding.UTF8.GetBytes($"<!doctype html><html><head><title>Local test collection</title></head><body>{items}</body></html>"));
        });
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var url = server.Prefix + "/collection.html";
            var inbox = new InboxStore(Path.Combine(root, "inbox.db"));
            var entry = new InboxCapture(Guid.NewGuid(), url, DateTimeOffset.UtcNow);
            inbox.Save([entry]);
            inbox.SetWatched(entry.RequestId, true);
            using var queue = new QueueStore(storage);
            var queued = new List<Track>();
            var watcher = new PlaylistWatcher(inbox);
            async Task<(bool, IReadOnlyList<Track>)> Inspect(string source, CancellationToken token)
                => await engine.InspectSourceAsync(source, true, token, strictWatchCheck: true);
            WatchQueueCommit Commit(IReadOnlyList<Track> rows)
            {
                queued.AddRange(rows);
                Assert.True(queue.Save(queued));
                return new(rows.Select(r => r.Key).ToArray(), rows.Count);
            }
            async Task<WatchCheckResult> Check() => await watcher.CheckAsync(inbox.Read().Single(), Inspect, _ => false, Commit, cancellation.Token);
            var preview = await Inspect(url, cancellation.Token);
            Assert.True(preview.Item1);
            Assert.Equal(2, preview.Item2.Count);
            Assert.All(preview.Item2, row =>
            {
                Assert.False(string.IsNullOrWhiteSpace(row.Id), "Flat playlist entry lacks stable ID.");
                Assert.False(string.IsNullOrWhiteSpace(row.Extractor), "Flat playlist entry lacks extractor identity.");
            });
            var initial = await Check();
            Assert.True(initial.Succeeded, initial.Error);
            Assert.Equal(2, initial.BaselineCount);
            Assert.Empty(queued);
            Assert.Equal(0, (await Check()).AddedCount);
            Volatile.Write(ref count, 3);
            Assert.Equal(1, (await Check()).AddedCount);
            Assert.False(Assert.Single(queued).Selected);
            Assert.Equal(0, (await Check()).AddedCount);
            Assert.Equal(3, inbox.ReadSeen(entry.RequestId).Count);
            Volatile.Write(ref failed, 1);
            Assert.False((await Check()).Succeeded);
            Assert.Equal(3, inbox.ReadSeen(entry.RequestId).Count);
            Assert.NotNull(inbox.Read().Single().LastError);
            Assert.Single(queue.Restore().Tracks);
            Volatile.Write(ref failed, 0);
            var rss = new InboxCapture(Guid.NewGuid(), server.Prefix + "/feed.xml", DateTimeOffset.UtcNow);
            inbox.Save([rss]);
            inbox.SetWatched(rss.RequestId, true);
            var rssPreview = await Inspect(rss.Url, cancellation.Token);
            Assert.True(rssPreview.Item1);
            // A feed entry without a stable flat identity is not a seen key. If a future
            // extractor learns to provide a stable identity, the baseline may use it.
            var eligible = rssPreview.Item2.Count(r => !string.IsNullOrWhiteSpace(r.Id) &&
                !string.IsNullOrWhiteSpace(r.Extractor) && InboxStore.IsSourceUrl(r.Url) && !r.IsCollection && r.State != "Failed");
            var rssResult = await watcher.CheckAsync(inbox.Read().Single(e => e.RequestId == rss.RequestId), Inspect, _ => false,
                _ => throw new InvalidOperationException("Initial baseline must not enqueue media."), cancellation.Token);
            Assert.True(rssResult.Succeeded, rssResult.Error);
            Assert.Equal(eligible, rssResult.BaselineCount);
            Assert.Equal(eligible, inbox.ReadSeen(rss.RequestId).Count);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
