using System.Text.Json;

namespace MusicDownloader.Core;

public sealed record QueueRestoreResult(IReadOnlyList<Track> Tracks, string? Notice = null);

/// <summary>Owns one versioned queue file. Only one process/window can write it.</summary>
public sealed class QueueStore : IDisposable
{
    private const string Filename = "queue.json";
    private readonly Storage storage;
    private readonly FileStream? ownership;
    private bool canSave;
    public bool CanSave => canSave;

    public QueueStore(Storage storage)
    {
        this.storage = storage;
        try
        {
            ownership = new FileStream(Path.Combine(storage.Root, "queue.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            canSave = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public QueueRestoreResult Restore()
    {
        if (!CanSave) return new([], "Queue persistence is unavailable (another window may own it). This window's queue is session-only.");
        var path = Path.Combine(storage.Root, Filename);
        if (!File.Exists(path)) return new([]);
        try
        {
            var saved = JsonSerializer.Deserialize<SavedQueue>(File.ReadAllText(path));
            if (saved is not { Version: 1, Rows: not null }) throw new JsonException("Unsupported queue version.");
            var tracks = saved.Rows.Select(row => row?.Restore() ?? throw new JsonException("Invalid saved row.")).ToArray();
            return new(tracks, $"Restored {tracks.Length} items from your last session.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            try
            {
                var backup = path + ".bad";
                if (File.Exists(backup)) backup += "." + Guid.NewGuid().ToString("N");
                File.Move(path, backup);
                return new([], "The saved queue was unreadable and has been kept as a .bad file. Started with an empty queue.");
            }
            catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException)
            {
                // Do not overwrite the only existing copy if it could not be preserved.
                canSave = false;
                return new([], "The saved queue could not be read or backed up. Queue saving is disabled for this session.");
            }
        }
    }

    public bool Save(IEnumerable<Track> tracks)
    {
        if (!CanSave) return false;
        try
        {
            storage.Save(Filename, new SavedQueue(1, tracks.Select(SavedRow.From).ToArray()));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public void Dispose()
    {
        canSave = false;
        ownership?.Dispose();
    }

    // Explicit versioned shape; never serialize a live Track or its event subscribers.
    private sealed record SavedQueue(int Version, SavedRow[] Rows);
    private sealed record SavedAudio(AudioFormat Format, AudioQuality Quality, long? StartMs, long? EndMs,
        bool SplitChapters, string? SponsorBlockCategories, bool? NormalizeLoudness, int? TargetLufs, double? FadeOutSeconds,
        MediaMode Mode, VideoContainer Container, VideoResolution Resolution)
    {
        public static SavedAudio From(AudioSelection audio) => new(audio.Format, audio.Quality, audio.Clip?.StartMs, audio.Clip?.EndMs,
            audio.SplitChapters, audio.SponsorBlockCategories, audio.Processing?.NormalizeLoudness, audio.Processing?.TargetLufs,
            audio.Processing?.FadeOutSeconds, audio.Mode, audio.Container, audio.Resolution);
        public AudioSelection Restore() => new(Format, Quality, StartMs is { } start ? ClipRange.Create(start, EndMs) : null,
            SplitChapters, SponsorBlockCategories, NormalizeLoudness is { } normalize ? new AudioProcessing(normalize, TargetLufs ?? -14, FadeOutSeconds ?? 0) : null,
            Mode, Container, Resolution);
    }

    private sealed record SavedRow(string Url, string Id, string Extractor, string Group, bool IsCollection, bool RequiresPreview,
        bool Selected, string Title, string State, string Detail, string LocalPath, string[] AdditionalPaths, SavedAudio? LastAudio,
        double? DurationSeconds = null, string? ThumbnailUrl = null, long? ClipStartMs = null, long? ClipEndMs = null)
    {
        public static SavedRow From(Track t) => new(t.Url, t.Id, t.Extractor, t.Group, t.IsCollection, t.RequiresPreview,
            t.Selected, t.Title, t.State, t.Detail, t.LocalPath, t.AdditionalPaths.ToArray(),
            t.LastAudioSelection is { } audio ? SavedAudio.From(audio) : null, t.DurationSeconds, t.ThumbnailUrl,
            t.Clip?.StartMs, t.Clip?.EndMs);

        public Track Restore()
        {
            var validUrl = InboxStore.IsSourceUrl(Url ?? "");
            var state = State is "Ready" or "Failed" or "Completed" or "Skipped" or "Missing file" or "Collection - expand" ? State : "Ready";
            var detail = state == State ? Detail ?? "" : "Interrupted work is ready to retry.";
            var path = LocalPath ?? "";
            var extras = AdditionalPaths ?? [];
            if (state == "Completed" && (!File.Exists(path) || extras.Any(p => !File.Exists(p))) ||
                state == "Skipped" && path.Length > 0 && !File.Exists(path))
            {
                state = "Missing file";
                detail = "A saved output is missing from disk.";
            }
            if (!validUrl && state is "Ready" or "Collection - expand")
            {
                state = "Failed";
                detail = "This saved entry has no usable source URL.";
            }
            return new Track { Url = Url ?? "", Id = Id ?? "", Extractor = Extractor ?? "", Group = Group ?? "", IsCollection = IsCollection,
                RequiresPreview = RequiresPreview || !validUrl, Selected = validUrl && Selected, Title = Title ?? "", State = state, Detail = detail,
                LocalPath = path, AdditionalPaths = extras.ToList(), LastAudioSelection = LastAudio?.Restore(), DurationSeconds = DurationSeconds, ThumbnailUrl = ThumbnailUrl,
                Clip = ClipStartMs is { } start ? ClipRange.Create(start, ClipEndMs) : null,
                Progress = state is "Completed" or "Skipped" ? 100 : 0 };
        }
    }
}
