using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicDownloader.Core;

public sealed class Storage
{
    public string Root { get; }
    public string ArchivePath => Path.Combine(Root, "download-archive.txt");
    private readonly string historyLockName;
    public Storage(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Directory.CreateDirectory(Root);
        historyLockName = "TrackHarbor-History-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Root.ToUpperInvariant())));
    }
    public T? Read<T>(string file)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Root, file))); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return default; }
    }
    public void Save<T>(string file, T value)
    {
        var target = Path.Combine(Root, file);
        File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(target + ".tmp", target, true);
    }
    public string? Locate(string key) => WithHistoryLock(() =>
        Read<Dictionary<string, string>>("history.json") is { } paths && paths.TryGetValue(key, out var path) && File.Exists(path) ? path : null);
    public string? Locate(Track track, AudioSelection audio) =>
        Locate(audio.HistoryKey(track)) is { } path && audio.MatchesFile(path) ? path : null;
    public void Remember(Track track, AudioSelection audio, string path) => Remember(audio.HistoryKey(track), path);

    public void Remember(string key, string path) => WithHistoryLock(() =>
    {
        if (!File.Exists(path)) return false;
        var paths = Read<Dictionary<string, string>>("history.json") ?? new();
        paths[key] = Path.GetFullPath(path);
        Save("history.json", paths);
        return true;
    });
    // Archives are per format. A clip shares its format's file but records "id@start-end", so the
    // plain "extractor id" line that means "the full track is done" is only ever written for full tracks.
    private string ArchiveFor(AudioSelection audio) => audio.WithoutClip == default ? ArchivePath
        : Path.Combine(Root, $"download-archive-{audio.Profile}.txt");

    public bool IsArchived(Track track, AudioSelection audio = default) =>
        WithHistoryLock(() => HasArchiveEntry(track, audio.ArchiveId(track), ArchiveFor(audio)));

    private static bool HasArchiveEntry(Track track, string id, string archive)
    {
        if (string.IsNullOrWhiteSpace(track.Id) || !File.Exists(archive)) return false;
        return File.ReadLines(archive).Any(line =>
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 && string.Equals(parts[0], track.Extractor, StringComparison.OrdinalIgnoreCase) && string.Equals(parts[1], id, StringComparison.Ordinal);
        });
    }

    internal void RecordArchive(Track track, AudioSelection audio) => WithHistoryLock(() =>
    {
        var archive = ArchiveFor(audio);
        var id = audio.ArchiveId(track);
        if (string.IsNullOrWhiteSpace(track.Id) || string.IsNullOrWhiteSpace(track.Extractor) || HasArchiveEntry(track, id, archive)) return false;
        File.AppendAllText(archive, $"{track.Extractor.ToLowerInvariant()} {id}{Environment.NewLine}");
        return true;
    });

    private T WithHistoryLock<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, historyLockName);
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { }
        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }
}

public static class PlaylistExporter
{
    public static int Export(string path, IEnumerable<Track> tracks)
    {
        var lines = new List<string> { "#EXTM3U" };
        int omitted = 0;
        foreach (var track in tracks.Where(t => t.Selected && !t.IsCollection))
        {
            if (track.State is "Failed" or "Cancelled") { omitted++; continue; }
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(track.LocalPath)) candidates.Add(track.LocalPath);
            foreach (var extra in track.AdditionalPaths)
                if (!string.IsNullOrEmpty(extra)) candidates.Add(extra);
            if (candidates.Count == 0) { omitted++; continue; }

            foreach (var item in candidates)
            {
                if (!File.Exists(item)) { omitted++; continue; }
                var full = Path.GetFullPath(item);
                if (full.Contains('\n') || full.Contains('\r')) { omitted++; continue; }
                var label = candidates.Count > 1
                    ? Path.GetFileNameWithoutExtension(full)
                    : track.Title;
                lines.Add("#EXTINF:-1," + label.Replace('\r', ' ').Replace('\n', ' '));
                lines.Add(full);
            }
        }
        File.WriteAllLines(path, lines, new UTF8Encoding(false));
        return omitted;
    }
}
