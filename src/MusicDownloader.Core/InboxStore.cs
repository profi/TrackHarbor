using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MusicDownloader.Core;

public sealed record InboxCapture(Guid RequestId, string Url, DateTimeOffset CapturedAt, string? Title = null, bool IsWatched = false, DateTimeOffset? LastCheckedAt = null,
    bool WatchInitialized = false, string? TitleFilter = null, string? LastError = null, DateTimeOffset? LastAttemptAt = null);

public sealed class InboxStore(string databasePath)
{
    public int Save(IEnumerable<InboxCapture> captures)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inbox (request_id, url, title, captured_at)
            SELECT $id, $url, $title, $capturedAt
            WHERE NOT EXISTS (SELECT 1 FROM inbox WHERE url = $url)
            ON CONFLICT(request_id) DO NOTHING;
            """;

        var saved = 0;
        foreach (var capture in captures)
        {
            if (capture.RequestId == Guid.Empty || !IsSourceUrl(capture.Url))
                throw new ArgumentException("An inbox capture requires a request ID and an HTTP or HTTPS URL.");

            command.Parameters.Clear();
            command.Parameters.AddWithValue("$id", capture.RequestId.ToString("D"));
            command.Parameters.AddWithValue("$url", capture.Url);
            command.Parameters.AddWithValue("$title", (object?)capture.Title ?? DBNull.Value);
            command.Parameters.AddWithValue("$capturedAt", capture.CapturedAt.ToString("O", CultureInfo.InvariantCulture));
            saved += command.ExecuteNonQuery();
        }
        transaction.Commit();
        return saved;
    }

    public IReadOnlyList<InboxCapture> Read()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT request_id, url, title, captured_at, is_watched, last_checked_at, watch_initialized, title_filter, last_error, last_attempt_at FROM inbox ORDER BY position;";
        using var reader = command.ExecuteReader();
        var entries = new List<InboxCapture>();
        while (reader.Read())
        {
            entries.Add(new InboxCapture(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                DateTimeOffset.ParseExact(reader.GetString(3), "O", CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                !reader.IsDBNull(4) && reader.GetInt64(4) != 0,
                reader.IsDBNull(5) ? null : DateTimeOffset.ParseExact(reader.GetString(5), "O", CultureInfo.InvariantCulture),
                reader.GetInt64(6) != 0, reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : DateTimeOffset.ParseExact(reader.GetString(9), "O", CultureInfo.InvariantCulture)));
        }
        return entries;
    }

    public bool SetWatched(Guid requestId, bool isWatched)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE inbox SET is_watched = $watched WHERE request_id = $id;";
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        command.Parameters.AddWithValue("$watched", isWatched ? 1 : 0);
        return command.ExecuteNonQuery() != 0;
    }

    public bool MarkChecked(Guid requestId, DateTimeOffset checkedAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE inbox SET last_checked_at = $checkedAt WHERE request_id = $id;";
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        command.Parameters.AddWithValue("$checkedAt", checkedAt.ToString("O", CultureInfo.InvariantCulture));
        return command.ExecuteNonQuery() != 0;
    }

    public bool Remove(Guid requestId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM inbox WHERE request_id = $id;";
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        return command.ExecuteNonQuery() != 0;
    }

    public bool EditUrl(Guid requestId, string url)
    {
        if (!IsSourceUrl(url))
            throw new ArgumentException("Enter an HTTP or HTTPS URL.", nameof(url));

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE inbox SET url = $url, title = NULL, watch_initialized = 0, last_checked_at = NULL, last_error = NULL, last_attempt_at = NULL
            WHERE request_id = $id
              AND NOT EXISTS (SELECT 1 FROM inbox WHERE url = $url AND request_id <> $id);
            """;
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        command.Parameters.AddWithValue("$url", url);
        if (command.ExecuteNonQuery() == 0) return false;
        using var clear = connection.CreateCommand();
        clear.Transaction = transaction;
        clear.CommandText = "DELETE FROM watched_seen WHERE request_id=$id";
        clear.Parameters.AddWithValue("$id", requestId.ToString("D"));
        clear.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    public bool SetTitleFilter(Guid requestId, string? filter)
    {
        var normalized = filter?.Trim();
        if (normalized?.Length > 200) throw new ArgumentException("Title filter must be 200 characters or shorter.");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE inbox SET title_filter=$filter WHERE request_id=$id";
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        command.Parameters.AddWithValue("$filter", string.IsNullOrEmpty(normalized) ? DBNull.Value : normalized);
        return command.ExecuteNonQuery() != 0;
    }

    public IReadOnlySet<string> ReadSeen(Guid requestId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT track_key FROM watched_seen WHERE request_id=$id";
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        using var reader = command.ExecuteReader();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) keys.Add(reader.GetString(0));
        return keys;
    }

    public bool CompleteWatchCheck(Guid requestId, string expectedUrl, IEnumerable<string> keys, DateTimeOffset checkedAt)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE inbox SET watch_initialized=1, last_checked_at=$at, last_attempt_at=$at, last_error=NULL WHERE request_id=$id AND is_watched=1 AND url=$url";
        update.Parameters.AddWithValue("$id", requestId.ToString("D"));
        update.Parameters.AddWithValue("$url", expectedUrl);
        update.Parameters.AddWithValue("$at", checkedAt.ToString("O", CultureInfo.InvariantCulture));
        if (update.ExecuteNonQuery() == 0) return false;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT OR IGNORE INTO watched_seen(request_id,track_key) VALUES($id,$key)";
        insert.Parameters.AddWithValue("$id", requestId.ToString("D"));
        var keyParameter = insert.Parameters.Add("$key", SqliteType.Text);
        foreach (var key in keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal))
        { keyParameter.Value = key; insert.ExecuteNonQuery(); }
        transaction.Commit();
        return true;
    }

    public void RecordWatchFailure(Guid requestId, string expectedUrl, string safeError, DateTimeOffset attemptedAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE inbox SET last_error=$error,last_attempt_at=$at WHERE request_id=$id AND is_watched=1 AND url=$url";
        command.Parameters.AddWithValue("$id", requestId.ToString("D"));
        command.Parameters.AddWithValue("$url", expectedUrl);
        command.Parameters.AddWithValue("$error", safeError);
        command.Parameters.AddWithValue("$at", attemptedAt.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    public static bool IsSourceUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http"
        && uri.Host.Length != 0
        && !url.Any(char.IsWhiteSpace);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            DefaultTimeout = 3,
            Pooling = false,
            ForeignKeys = true
        }.ToString());

        try
        {
            connection.Open();
            using var migration = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = migration;
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS inbox (
                    position INTEGER PRIMARY KEY,
                    request_id TEXT NOT NULL UNIQUE,
                    url TEXT NOT NULL,
                    title TEXT,
                    captured_at TEXT NOT NULL,
                    is_watched INTEGER NOT NULL DEFAULT 0,
                    last_checked_at TEXT,
                    watch_initialized INTEGER NOT NULL DEFAULT 0,
                    title_filter TEXT,
                    last_error TEXT,
                    last_attempt_at TEXT
                );
                CREATE INDEX IF NOT EXISTS inbox_url ON inbox(url);
                CREATE TABLE IF NOT EXISTS watched_seen (
                    request_id TEXT NOT NULL REFERENCES inbox(request_id) ON DELETE CASCADE,
                    track_key TEXT NOT NULL,
                    PRIMARY KEY(request_id,track_key)
                );
                """;
            command.ExecuteNonQuery();

            // Additive migration for databases created before watch mode existed.
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA table_info(inbox);";
                pragma.Transaction = migration;
                using var reader = pragma.ExecuteReader();
                while (reader.Read()) columns.Add(reader.GetString(1));
            }
            foreach (var (column, definition) in new[] { ("is_watched", "INTEGER NOT NULL DEFAULT 0"), ("last_checked_at", "TEXT"),
                ("watch_initialized", "INTEGER NOT NULL DEFAULT 0"), ("title_filter", "TEXT"), ("last_error", "TEXT"), ("last_attempt_at", "TEXT") })
            {
                if (columns.Contains(column)) continue;
                using var alter = connection.CreateCommand();
                alter.Transaction = migration;
                alter.CommandText = $"ALTER TABLE inbox ADD COLUMN {column} {definition};";
                alter.ExecuteNonQuery();
            }
            migration.Commit();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
