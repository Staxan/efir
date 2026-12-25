using Efir.Core;
using Microsoft.Data.Sqlite;

namespace Efir.Storage;

/// <summary>
/// Локальная SQLite-база избранного. Живёт в %AppData%\Efir и не уходит в сеть.
/// </summary>
public sealed class LibraryRepository : IDisposable
{
    private readonly SqliteConnection _connection;

    public LibraryRepository(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new SqliteConnection($"Data Source={databasePath}");
        _connection.Open();
        Initialize();
    }

    private void Initialize()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS favorites (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                cinema_id TEXT NOT NULL,
                kind INTEGER NOT NULL,
                title TEXT NOT NULL,
                url TEXT NOT NULL,
                poster_url TEXT NULL,
                position_seconds REAL NOT NULL DEFAULT 0,
                duration_seconds REAL NOT NULL DEFAULT 0,
                added_at TEXT NOT NULL,
                last_seen_at TEXT NOT NULL,
                UNIQUE(cinema_id, url)
            );
            CREATE INDEX IF NOT EXISTS ix_favorites_kind ON favorites(kind);
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Добавить или обновить элемент избранного (ключ — кинотеатр + url).</summary>
    public long Upsert(FavoriteItem item)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO favorites (cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at)
            VALUES ($cinema, $kind, $title, $url, $poster, $pos, $dur, $added, $seen)
            ON CONFLICT(cinema_id, url) DO UPDATE SET
                kind = excluded.kind,
                title = excluded.title,
                poster_url = excluded.poster_url,
                duration_seconds = excluded.duration_seconds,
                last_seen_at = excluded.last_seen_at;
            SELECT id FROM favorites WHERE cinema_id = $cinema AND url = $url;
            """;
        command.Parameters.AddWithValue("$cinema", item.CinemaId);
        command.Parameters.AddWithValue("$kind", (int)item.Kind);
        command.Parameters.AddWithValue("$title", item.Title);
        command.Parameters.AddWithValue("$url", item.Url);
        command.Parameters.AddWithValue("$poster", (object?)item.PosterUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$pos", item.PositionSeconds);
        command.Parameters.AddWithValue("$dur", item.DurationSeconds);
        command.Parameters.AddWithValue("$added", item.AddedAt.ToString("O"));
        command.Parameters.AddWithValue("$seen", item.LastSeenAt.ToString("O"));

        var id = Convert.ToInt64(command.ExecuteScalar());
        item.Id = id;
        return id;
    }

    /// <summary>Сохранить позицию просмотра, не трогая остальные поля.</summary>
    public void SavePosition(long id, double positionSeconds, double durationSeconds)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            UPDATE favorites
            SET position_seconds = $pos, duration_seconds = $dur, last_seen_at = $seen
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$pos", positionSeconds);
        command.Parameters.AddWithValue("$dur", durationSeconds);
        command.Parameters.AddWithValue("$seen", DateTimeOffset.Now.ToString("O"));
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Все избранные элементы, свежие — первыми.</summary>
    public List<FavoriteItem> All()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at
            FROM favorites
            ORDER BY last_seen_at DESC, id DESC;
            """;
        return ReadAll(command);
    }

    /// <summary>Избранное одного кинотеатра и типа.</summary>
    public List<FavoriteItem> ByKind(string cinemaId, MediaKind kind)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at
            FROM favorites
            WHERE cinema_id = $cinema AND kind = $kind
            ORDER BY last_seen_at DESC, id DESC;
            """;
        command.Parameters.AddWithValue("$cinema", cinemaId);
        command.Parameters.AddWithValue("$kind", (int)kind);
        return ReadAll(command);
    }

    /// <summary>«Продолжить просмотр»: начатое, но не досмотренное.</summary>
    public List<FavoriteItem> ContinueWatching(double minProgress = 0.02)
    {
        return All()
            .Where(i => i.Kind != MediaKind.Channel && i.PositionSeconds > 0)
            .Where(i => i.DurationSeconds <= 0 || i.PositionSeconds / i.DurationSeconds < 0.95 || i.PositionSeconds < 60)
            .Where(i => i.DurationSeconds <= 0 || i.PositionSeconds / i.DurationSeconds >= minProgress)
            .ToList();
    }

    public void Remove(long id)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM favorites WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public bool Exists(string cinemaId, string url)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(1) FROM favorites WHERE cinema_id = $cinema AND url = $url;";
        command.Parameters.AddWithValue("$cinema", cinemaId);
        command.Parameters.AddWithValue("$url", url);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static List<FavoriteItem> ReadAll(SqliteCommand command)
    {
        var result = new List<FavoriteItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new FavoriteItem
            {
                Id = reader.GetInt64(0),
                CinemaId = reader.GetString(1),
                Kind = (MediaKind)reader.GetInt32(2),
                Title = reader.GetString(3),
                Url = reader.GetString(4),
                PosterUrl = reader.IsDBNull(5) ? null : reader.GetString(5),
                PositionSeconds = reader.GetDouble(6),
                DurationSeconds = reader.GetDouble(7),
                AddedAt = DateTimeOffset.Parse(reader.GetString(8)),
                LastSeenAt = DateTimeOffset.Parse(reader.GetString(9))
            });
        }
        return result;
    }

    public void Dispose() => _connection.Dispose();
}
