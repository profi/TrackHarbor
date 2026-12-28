namespace MusicDownloader.Core;

public sealed class DownloadQueue(IDownloadEngine engine, IDownloadHistory? history = null)
{
    public async Task RunAsync(IEnumerable<Track> tracks, DownloadOptions options, bool retryOnly, CancellationToken token, int maxConcurrency = 1, bool includeUnchecked = false)
    {
        var jobs = tracks.Where(t => (t.Selected || includeUnchecked) && !t.IsCollection && !t.RequiresPreview &&
            (retryOnly ? t.State == "Failed" : CanDownload(t, t.ApplyClip(options.Audio)))).ToList();
        var limit = Math.Clamp(maxConcurrency, 1, 4);
        if (limit == 1)
        {
            foreach (var track in jobs)
            {
                if (token.IsCancellationRequested) break;
                await RunOneAsync(track, options, retryOnly, token);
                if (track.State == "Cancelled") break;
            }
            return;
        }

        using var gate = new SemaphoreSlim(limit, limit);
        var tasks = new List<Task>(jobs.Count);
        foreach (var track in jobs)
        {
            tasks.Add(Task.Run(async () =>
            {
                var acquired = false;
                try
                {
                    await gate.WaitAsync(token);
                    acquired = true;
                    if (token.IsCancellationRequested) return;
                    await RunOneAsync(track, options, retryOnly, token);
                }
                catch (OperationCanceledException)
                {
                    // Unstarted jobs remain Ready when cancelled before entering RunOneAsync.
                }
                finally
                {
                    if (acquired) gate.Release();
                }
            }, CancellationToken.None));
        }
        await Task.WhenAll(tasks);
    }

    private async Task RunOneAsync(Track track, DownloadOptions options, bool retryOnly, CancellationToken token)
    {
        track.State = "Resolving";
        track.Progress = 0;
        track.Detail = "";
        track.LocalPath = "";
        track.AdditionalPaths = [];
        var audio = retryOnly && track.LastAudioSelection is { } previous ? previous : track.ApplyClip(options.Audio);
        var jobOptions = options with { Audio = audio };
        track.LastAudioSelection = jobOptions.Audio;
        try
        {
            var progress = new InlineProgress(e => { if (e.Percent.HasValue) track.Progress = e.Percent.Value; if (e.State != null) track.State = e.State; });
            var result = await engine.DownloadAsync(track, jobOptions, progress, token);
            track.Detail = result.Detail;
            track.LocalPath = result.Path ?? "";
            track.AdditionalPaths = result.AdditionalPaths?.ToList() ?? [];
            if (result.State is "Completed" or "Skipped") track.Progress = 100;
            if (result.State == "Completed" && history != null)
            {
                try { history.RecordCompleted(track, jobOptions, result, DateTimeOffset.UtcNow); }
                catch (Exception) { track.Detail += " Download history could not be saved."; }
            }
            track.State = result.State;
        }
        catch (OperationCanceledException) { track.State = "Cancelled"; track.Detail = "Partial downloads may be resumed on the next attempt."; }
        catch (Exception) { track.State = "Failed"; track.Detail = "Download failed. Check tool paths, destination permissions and source availability."; }
    }

    private static bool CanDownload(Track track, AudioSelection audio) => track.State switch
    {
        "Ready" or "Cancelled" or "Missing file" => true,
        "Skipped" when track.LocalPath.Length == 0 => true,
        "Completed" or "Skipped" or "Failed" => track.LastAudioSelection is { } previous && previous != audio,
        _ => false
    };

    private sealed class InlineProgress(Action<EngineEvent> report) : IProgress<EngineEvent>
    {
        public void Report(EngineEvent value) => report(value);
    }
}
