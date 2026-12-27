namespace MusicDownloader.Core;

public sealed record WatchQueueCommit(IReadOnlyCollection<string> ReachedKeys, int AddedCount);
public sealed record WatchCheckResult(bool Succeeded, int AddedCount, int BaselineCount, string? Error = null);

public sealed class PlaylistWatcher(InboxStore inbox)
{
    private readonly SemaphoreSlim gate = new(1);

    public static bool IsDue(InboxCapture entry, WatchInterval interval, DateTimeOffset now)
    {
        if (!entry.IsWatched || interval == WatchInterval.Off || !Enum.IsDefined(interval)) return false;
        var previous = entry.LastAttemptAt ?? entry.LastCheckedAt;
        return previous == null || now - previous.Value >= TimeSpan.FromHours((int)interval);
    }

    public async Task<WatchCheckResult> CheckAsync(InboxCapture entry,
        Func<string, CancellationToken, Task<(bool IsCollection, IReadOnlyList<Track> Tracks)>> inspect,
        Func<Track, bool> isArchived, Func<IReadOnlyList<Track>, WatchQueueCommit> queue,
        CancellationToken token)
    {
        if (!await gate.WaitAsync(0, token)) return new(false, 0, 0, "A watched-playlist check is already running.");
        try
        {
            var preview = await inspect(entry.Url, token);
            token.ThrowIfCancellationRequested();
            var current = inbox.Read().FirstOrDefault(row => row.RequestId == entry.RequestId);
            if (current == null || !current.IsWatched || current.Url != entry.Url)
                return new(false, 0, 0, "The watched link changed during the check.");
            if (!preview.IsCollection) return Fail(current, "This link did not return a playlist.");

            var tracks = preview.Tracks.Where(t => !t.IsCollection && !string.IsNullOrWhiteSpace(t.Id) &&
                !string.IsNullOrWhiteSpace(t.Extractor) && InboxStore.IsSourceUrl(t.Url) && t.State != "Failed")
                .DistinctBy(t => t.Key, StringComparer.Ordinal).ToArray();
            if (!current.WatchInitialized)
            {
                return inbox.CompleteWatchCheck(current.RequestId, current.Url, tracks.Select(t => t.Key), DateTimeOffset.UtcNow)
                    ? new(true, 0, tracks.Length)
                    : new(false, 0, 0, "The watched link changed during the check.");
            }

            var seen = inbox.ReadSeen(current.RequestId);
            var filter = current.TitleFilter ?? "";
            var newRows = tracks.Where(t => !seen.Contains(t.Key) && !isArchived(t) &&
                (filter.Length == 0 || t.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToArray();
            foreach (var track in newRows) track.Selected = false;
            token.ThrowIfCancellationRequested();
            var reached = newRows.Length == 0 ? new WatchQueueCommit([], 0) : queue(newRows);
            var durable = reached.ReachedKeys.ToHashSet(StringComparer.Ordinal);
            if (newRows.Any(t => !durable.Contains(t.Key))) return Fail(current, "New tracks could not be saved to the queue. They can be rediscovered next time.");
            return inbox.CompleteWatchCheck(current.RequestId, current.Url, newRows.Select(t => t.Key), DateTimeOffset.UtcNow)
                ? new(true, reached.AddedCount, 0)
                : new(false, 0, 0, "The watched link changed during the check.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Fail(entry, "Could not check this playlist. Check the source, tool settings and connection."); }
        finally { gate.Release(); }
    }

    private WatchCheckResult Fail(InboxCapture entry, string safeMessage)
    {
        // Store only fixed safe status text, never raw extractor error, URLs or credentials.
        try { inbox.RecordWatchFailure(entry.RequestId, entry.Url, safeMessage, DateTimeOffset.UtcNow); }
        catch (Exception) { }
        return new(false, 0, 0, safeMessage);
    }
}
