using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class ConcurrencyTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-concurrency-" + Guid.NewGuid());
    public ConcurrencyTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private sealed class CountingEngine(Func<Track, CancellationToken, Task<DownloadResult>> handler) : IDownloadEngine
    {
        public Task<DownloadResult> DownloadAsync(Track track, DownloadOptions options, IProgress<EngineEvent> progress, CancellationToken token)
            => handler(track, token);
    }

    [Fact]
    public async Task ParallelQueueHonorsLimitAndIsolatesFailures()
    {
        var active = 0;
        var peak = 0;
        var gate = new object();

        var engine = new CountingEngine(async (track, _) =>
        {
            lock (gate)
            {
                active++;
                if (active > peak) peak = active;
            }
            try
            {
                await Task.Delay(60);
                if (track.Id == "bad") throw new IOException("boom");
                return new("Completed", "OK");
            }
            finally
            {
                lock (gate) active--;
            }
        });

        Track[] tracks = [new() { Id = "1" }, new() { Id = "bad" }, new() { Id = "2" }, new() { Id = "3" }, new() { Id = "4" }];
        await new DownloadQueue(engine).RunAsync(tracks, new(root, null, true), false, CancellationToken.None, maxConcurrency: 2);

        Assert.InRange(peak, 2, 2);
        Assert.Equal("Failed", tracks[1].State);
        Assert.Equal(4, tracks.Count(t => t.State == "Completed"));
    }

    [Fact]
    public async Task ParallelCancellationLeavesUnstartedJobsReady()
    {
        using var cts = new CancellationTokenSource();
        var engine = new CountingEngine(async (_, token) =>
        {
            cts.Cancel();
            await Task.Delay(20, CancellationToken.None);
            token.ThrowIfCancellationRequested();
            return new("Completed", "OK");
        });

        Track[] tracks = [new() { Id = "1" }, new() { Id = "2" }, new() { Id = "3" }, new() { Id = "4" }];
        await new DownloadQueue(engine).RunAsync(tracks, new(root, null, true), false, cts.Token, maxConcurrency: 1);

        Assert.Equal("Cancelled", tracks[0].State);
        Assert.All(tracks.Skip(1), t => Assert.Equal("Ready", t.State));
    }
}
