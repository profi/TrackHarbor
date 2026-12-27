using MusicDownloader.Core;
using Xunit;

namespace MusicDownloader.Core.Tests;

public sealed class QueueTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MusicDownloader-tests-" + Guid.NewGuid());
    public QueueTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private sealed class FakeEngine : IDownloadEngine
    {
        public readonly List<string> Calls = new();
        public readonly List<AudioSelection> Selections = new();
        public Func<Track, CancellationToken, DownloadResult> Result = (t, _) => t.Id == "bad" ? new("Failed", "Unavailable") : new("Completed", "OK");
        public Task<DownloadResult> DownloadAsync(Track track, DownloadOptions options, IProgress<EngineEvent> progress, CancellationToken token)
        { Calls.Add(track.Id); Selections.Add(options.Audio); return Task.FromResult(Result(track, token)); }
    }
    [Fact]
    public async Task CompletedRowCanDownloadAnotherFormatAndRetryKeepsFailedFormat()
    {
        var engine = new FakeEngine();
        var queue = new DownloadQueue(engine);
        var track = new Track { Id = "track" };
        var mp3 = new DownloadOptions(root, null, true);
        var flac = mp3 with { Audio = new(AudioFormat.Flac) };
        await queue.RunAsync([track], mp3, false, default);
        await queue.RunAsync([track], mp3, false, default);
        engine.Result = (_, _) => new("Failed", "Temporary failure");
        await queue.RunAsync([track], flac, false, default);
        Assert.Equal("Failed", track.State);
        engine.Result = (_, _) => new("Completed", "Retried");
        await queue.RunAsync([track], mp3, true, default);
        Assert.Equal("Completed", track.State);
        Assert.Equal(new[] { mp3.Audio, flac.Audio, flac.Audio }, engine.Selections);
    }
    [Fact]
    public async Task UnverifiedFilenameCanBeRetriedWithANewName()
    {
        var engine = new FakeEngine { Result = (_, _) => new("Skipped", "Filename exists") };
        var queue = new DownloadQueue(engine);
        var track = new Track { Id = "track" };
        var options = new DownloadOptions(root, "first", true, new(AudioFormat.Flac));
        await queue.RunAsync([track], options, false, default);
        engine.Result = (_, _) => new("Completed", "New filename");
        await queue.RunAsync([track], options with { Filename = "second" }, false, default);
        Assert.Equal("Completed", track.State);
    }
    [Fact]
    public async Task BatchContinuesInOrderAndRetryOnlyRerunsFailures()
    {
        var engine = new FakeEngine();
        var queue = new DownloadQueue(engine);
        Track[] tracks = [new() { Id = "first" }, new() { Id = "bad" }, new() { Id = "last" }, new() { Id = "unselected", Selected = false }, new() { Id = "collection", IsCollection = true }];
        var options = new DownloadOptions(root, null, true);
        await queue.RunAsync(tracks, options, false, default);
        Assert.Equal(new[] { "first", "bad", "last" }, engine.Calls);
        Assert.Equal("Completed", tracks[2].State);
        engine.Calls.Clear();
        engine.Result = (_, _) => new("Completed", "Retried");
        await queue.RunAsync(tracks, options, true, default);
        Assert.Equal(new[] { "bad" }, engine.Calls);
        Assert.All(tracks.Take(3), t => Assert.Equal("Completed", t.State));
    }
    [Fact]
    public async Task CancellationStopsRemainingItemsWithoutReportingFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var engine = new FakeEngine { Result = (_, _) => { cancellation.Cancel(); throw new OperationCanceledException(); } };
        Track[] tracks = [new() { Id = "first" }, new() { Id = "second" }];
        await new DownloadQueue(engine).RunAsync(tracks, new(root, null, true), false, cancellation.Token);
        Assert.Equal("Cancelled", tracks[0].State);
        Assert.Equal("Ready", tracks[1].State);
        Assert.Single(engine.Calls);
    }
    [Fact]
    public async Task ExceptionInOneItemDoesNotStopFollowingItem()
    {
        var engine = new FakeEngine { Result = (t, _) => t.Id == "bad" ? throw new IOException("secret credential") : new("Completed", "OK") };
        Track[] tracks = [new() { Id = "bad" }, new() { Id = "good" }];
        await new DownloadQueue(engine).RunAsync(tracks, new(root, null, true), false, default);
        Assert.Equal("Completed", tracks[1].State);
        Assert.DoesNotContain("secret", tracks[0].Detail);
    }
    [Fact]
    public void ExportPreservesOrderAndOmitsMissingFailedAndUnselectedFiles()
    {
        var a = Path.Combine(root, "Á song.mp3"); var b = Path.Combine(root, "Second.mp3");
        File.WriteAllText(a, "test"); File.WriteAllText(b, "test");
        Track[] tracks = [new() { Title = "Second", LocalPath = b, State = "Completed" }, new() { Title = "missing", LocalPath = Path.Combine(root, "missing.mp3") }, new() { Title = "Á song", LocalPath = a, State = "Skipped" }, new() { Title = "failed", LocalPath = a, State = "Failed" }, new() { LocalPath = a, Selected = false }];
        var target = Path.Combine(root, "set.m3u8");
        Assert.Equal(2, PlaylistExporter.Export(target, tracks));
        Assert.Equal(new[] { "#EXTM3U", "#EXTINF:-1,Second", b, "#EXTINF:-1,Á song", a }, File.ReadAllLines(target));
    }
    [Fact]
    public void ArchiveSourceIdsAreCaseSensitive()
    {
        var storage = new Storage(root);
        File.WriteAllText(storage.ArchivePath, "youtube AbCd\n");
        Assert.True(storage.IsArchived(new() { Extractor = "Youtube", Id = "AbCd" }));
        Assert.False(storage.IsArchived(new() { Extractor = "Youtube", Id = "abcd" }));
    }
    [Fact]
    public void ArchiveIsIndependentOfLocalFileExistenceAndHistorySurvivesRestart()
    {
        var storage = new Storage(root);
        var track = new Track { Extractor = "Soundcloud", Id = "123" };
        File.WriteAllText(storage.ArchivePath, "soundcloud 123\n");
        Assert.True(storage.IsArchived(track));
        Assert.Null(storage.Locate(track.Key));
        var local = Path.Combine(root, "song.mp3"); File.WriteAllText(local, "test");
        storage.Remember(track.Key, local);
        var reopened = new Storage(root);
        Assert.Equal(local, reopened.Locate(track.Key));
        File.Delete(local);
        Assert.Null(reopened.Locate(track.Key));
        Assert.True(reopened.IsArchived(track));
    }
    [Fact]
    public async Task SeparateStorageInstancesKeepBothAudioVersions()
    {
        var track = new Track { Extractor = "Soundcloud", Id = "123" };
        var mp3 = Path.Combine(root, "track.mp3");
        var flac = Path.Combine(root, "track.flac");
        File.WriteAllText(mp3, "first output");
        File.WriteAllText(flac, "second output");
        var first = new Storage(root);
        var second = new Storage(root);
        var flacAudio = new AudioSelection(AudioFormat.Flac);
        await Task.WhenAll(Task.Run(() => first.Remember(track, default, mp3)), Task.Run(() => second.Remember(track, flacAudio, flac)));
        Assert.Equal(mp3, first.Locate(track, default));
        Assert.Equal(flac, first.Locate(track, flacAudio));
        Assert.Equal(mp3, second.Locate(track, default));
        Assert.Equal(flac, second.Locate(track, flacAudio));
    }
}
