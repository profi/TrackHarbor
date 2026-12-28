using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MusicDownloader.Core;

public sealed record HistoryEntry(long Id, string Title, string Url, string Service, string Format, string Path,
    DateTimeOffset? CompletedAt, AudioSelection? Audio, string? Destination, string? Filename, bool EmbedCoverArt,
    LyricsMode LyricsMode, string LyricsLanguages)
{
    public bool FileExists => File.Exists(Path);
    public bool FolderExists => Directory.Exists(System.IO.Path.GetDirectoryName(Path));
    public bool HasSourceLink => InboxStore.IsSourceUrl(Url);
    public bool CanDownloadAgain => Audio.HasValue && HasSourceLink;
    public DownloadOptions? RedownloadOptions()
    {
        if (!CanDownloadAgain || Audio is not { } audio) return null;
        var folder = audio.SplitChapters ? Destination : System.IO.Path.GetDirectoryName(Path);
        if (string.IsNullOrWhiteSpace(folder) || !System.IO.Path.IsPathFullyQualified(folder)) return null;
        return new(folder, audio.SplitChapters ? Filename : System.IO.Path.GetFileNameWithoutExtension(Path), false, audio,
            EmbedCoverArt, LyricsMode, LyricsLanguages);
    }
}

public interface IDownloadHistory
{
    void RecordCompleted(Track track, DownloadOptions options, DownloadResult result, DateTimeOffset completedAt);
}

/// <summary>Searchable history; does not change or replace the duplicate-detection archive.</summary>
public sealed class HistoryStore(Storage storage) : IDownloadHistory
{
    private string DatabasePath => Path.Combine(storage.Root, "download-history.db");

    public void RecordCompleted(Track track, DownloadOptions options, DownloadResult result, DateTimeOffset completedAt)
    {
        if (result.State != "Completed") return;
        var paths = (result.Path is { Length: > 0 } main ? new[] { main } : Array.Empty<string>())
            .Concat(result.AdditionalPaths ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray();
        if (paths.Length == 0) throw new IOException("No verified output to record.");
        using var connection = Open(paths);
        using var transaction = connection.BeginTransaction();
        foreach (var path in paths)
            Insert(connection, transaction, paths.Length == 1 ? track.Title : Path.GetFileNameWithoutExtension(path), track.Url,
                InboxStore.IsSourceUrl(track.Url) ? LinkScan.ServiceName(track.Url) : track.Extractor, FormatOf(path), path,
                completedAt, options);
        transaction.Commit();
    }

    public IReadOnlyList<HistoryEntry> Read(string? query = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id,title,url,service,format,path,completed_at,audio,destination,filename,cover_art,lyrics_mode,lyrics_languages FROM downloads ORDER BY completed_at DESC,id DESC";
        using var reader = command.ExecuteReader();
        var rows = new List<HistoryEntry>();
        var search = query?.Trim() ?? "";
        while (reader.Read())
        {
            var row = new HistoryEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : DateTimeOffset.ParseExact(reader.GetString(6), "O", CultureInfo.InvariantCulture),
                reader.IsDBNull(7) ? null : JsonSerializer.Deserialize<AudioSelection>(reader.GetString(7)),
                reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetBoolean(10), (LyricsMode)reader.GetInt32(11), reader.GetString(12));
            if (search.Length == 0 || row.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                row.Service.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                row.Url.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                System.IO.Path.GetFileName(row.Path).Contains(search, StringComparison.OrdinalIgnoreCase)) rows.Add(row);
        }
        return rows;
    }

    public bool Remove(long id) => Remove([id]) != 0;

    public int Remove(IEnumerable<long> ids)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM downloads WHERE id=$id";
        var id = command.Parameters.AddWithValue("$id", 0L);
        var removed = 0;
        foreach (var value in ids)
        {
            id.Value = value;
            removed += command.ExecuteNonQuery();
        }
        transaction.Commit();
        return removed;
    }

    private SqliteConnection Open(IReadOnlyCollection<string>? currentOutputs = null)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, DefaultTimeout = 5, Pooling = false }.ToString());
        try
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS downloads (
                        id INTEGER PRIMARY KEY, title TEXT NOT NULL, url TEXT NOT NULL, service TEXT NOT NULL,
                        format TEXT NOT NULL, path TEXT NOT NULL, completed_at TEXT, audio TEXT, destination TEXT,
                        filename TEXT, cover_art INTEGER NOT NULL DEFAULT 0, lyrics_mode INTEGER NOT NULL DEFAULT 0,
                        lyrics_languages TEXT NOT NULL DEFAULT 'en,.*'
                    );
                    CREATE TABLE IF NOT EXISTS history_migrations (name TEXT PRIMARY KEY);
                    """;
                command.ExecuteNonQuery();
            }
            ImportLegacy(connection, currentOutputs);
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private void ImportLegacy(SqliteConnection connection, IReadOnlyCollection<string>? currentOutputs)
    {
        using var transaction = connection.BeginTransaction();
        using var mark = connection.CreateCommand();
        mark.Transaction = transaction;
        mark.CommandText = "INSERT OR IGNORE INTO history_migrations(name) VALUES('history.json-v1')";
        if (mark.ExecuteNonQuery() == 0) { transaction.Commit(); return; }
        var legacy = storage.Read<Dictionary<string, string>>("history.json");
        if (legacy == null && File.Exists(Path.Combine(storage.Root, "history.json"))) return; // Retry unreadable legacy files later.
        if (legacy != null)
        {
            foreach (var entry in legacy.Where(p => !string.IsNullOrWhiteSpace(p.Value) &&
                !(currentOutputs?.Contains(p.Value, StringComparer.OrdinalIgnoreCase) ?? false)).DistinctBy(p => p.Value, StringComparer.OrdinalIgnoreCase))
            {
                var extractor = entry.Key.Split('|')[^1].Split(':')[0];
                Insert(connection, transaction, Path.GetFileNameWithoutExtension(entry.Value), "", extractor, FormatOf(entry.Value), entry.Value, null, null);
            }
        }
        transaction.Commit();
    }

    private static string FormatOf(string path) => Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, string title, string url, string service,
        string format, string path, DateTimeOffset? completedAt, DownloadOptions? options)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO downloads(title,url,service,format,path,completed_at,audio,destination,filename,cover_art,lyrics_mode,lyrics_languages)
            VALUES($title,$url,$service,$format,$path,$date,$audio,$destination,$filename,$art,$lyrics,$languages)
            """;
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$service", service);
        command.Parameters.AddWithValue("$format", format);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$date", (object?)completedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$audio", options == null ? DBNull.Value : JsonSerializer.Serialize(options.Audio));
        command.Parameters.AddWithValue("$destination", (object?)options?.Destination ?? DBNull.Value);
        command.Parameters.AddWithValue("$filename", (object?)options?.Filename ?? DBNull.Value);
        command.Parameters.AddWithValue("$art", options?.EmbedCoverArt == true ? 1 : 0);
        command.Parameters.AddWithValue("$lyrics", (int)(options?.LyricsMode ?? LyricsMode.None));
        command.Parameters.AddWithValue("$languages", options?.LyricsLanguages ?? "en,.*");
        command.ExecuteNonQuery();
    }
}
