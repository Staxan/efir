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
                group_id INTEGER NULL,
                pinned INTEGER NOT NULL DEFAULT 0,
                sort_order INTEGER NOT NULL DEFAULT 0,
                auto_tracked INTEGER NOT NULL DEFAULT 0,
                UNIQUE(cinema_id, url)
            );
            CREATE INDEX IF NOT EXISTS ix_favorites_kind ON favorites(kind);

            CREATE TABLE IF NOT EXISTS channel_groups (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                cinema_id TEXT NOT NULL,
                name TEXT NOT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0,
                UNIQUE(cinema_id, name)
            );
            """;
        command.ExecuteNonQuery();
        EnsureColumns();
    }

    /// <summary>Добавляет колонки группы/закрепления в уже существующую базу (миграция).</summary>
    private void EnsureColumns()
    {
        var existing = new HashSet<string>();
        using (var info = _connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(favorites);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                existing.Add(reader.GetString(1));
            }
        }

        foreach (var (name, definition) in new[]
                 {
                     ("group_id", "INTEGER NULL"),
                     ("pinned", "INTEGER NOT NULL DEFAULT 0"),
                     ("sort_order", "INTEGER NOT NULL DEFAULT 0"),
                     ("auto_tracked", "INTEGER NOT NULL DEFAULT 0")
                 })
        {
            if (existing.Contains(name)) continue;
            using var alter = _connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE favorites ADD COLUMN {name} {definition};";
            alter.ExecuteNonQuery();
        }
    }

    /// <summary>Добавить или обновить элемент избранного (ключ — кинотеатр + url).</summary>
    public long Upsert(FavoriteItem item)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO favorites (cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order)
            VALUES ($cinema, $kind, $title, $url, $poster, $pos, $dur, $added, $seen, $group, $pinned, $sort)
            ON CONFLICT(cinema_id, url) DO UPDATE SET
                kind = excluded.kind,
                title = excluded.title,
                poster_url = excluded.poster_url,
                duration_seconds = excluded.duration_seconds,
                last_seen_at = excluded.last_seen_at,
                group_id = excluded.group_id,
                auto_tracked = 0;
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
        command.Parameters.AddWithValue("$group", (object?)item.GroupId ?? DBNull.Value);
        command.Parameters.AddWithValue("$pinned", item.Pinned ? 1 : 0);
        command.Parameters.AddWithValue("$sort", item.SortOrder);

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
            SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order
            FROM favorites
            ORDER BY pinned DESC, sort_order ASC, last_seen_at DESC, id DESC;
            """;
        return ReadAll(command);
    }

    /// <summary>Избранное одного кинотеатра и типа.</summary>
    public List<FavoriteItem> ByKind(string cinemaId, MediaKind kind)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order
            FROM favorites
            WHERE cinema_id = $cinema AND kind = $kind AND auto_tracked = 0
            ORDER BY pinned DESC, sort_order ASC, last_seen_at DESC, id DESC;
            """;
        command.Parameters.AddWithValue("$cinema", cinemaId);
        command.Parameters.AddWithValue("$kind", (int)kind);
        return ReadAll(command);
    }

    /// <summary>«Продолжить просмотр»: начатое, но не досмотренное.</summary>
    public List<FavoriteItem> ContinueWatching(string cinemaId)
    {
        return All()
            .Where(i => i.CinemaId == cinemaId)
            .Where(i => i.Kind != MediaKind.Channel && i.PositionSeconds > 0)
            // Досмотренным считаем только то, где позиция реально у конца.
            .Where(i => i.DurationSeconds <= 0 || i.PositionSeconds < i.DurationSeconds - 30)
            .OrderBy(i => i.Pinned ? 0 : 1)
            .ThenByDescending(i => i.LastSeenAt)
            .ToList();
    }

    /// <summary>
    /// Автоучёт просмотра: пишем позицию по текущей странице.
    /// Если записи ещё нет — создаём её как «просмотренное» (auto_tracked = 1),
    /// чтобы она не смешивалась с руками добавленным избранным.
    /// </summary>
    public void SaveWatched(string cinemaId, MediaKind kind, string title, string url,
        double positionSeconds, double durationSeconds)
    {
        using (var update = _connection.CreateCommand())
        {
            update.CommandText = """
                UPDATE favorites
                SET position_seconds = $pos, duration_seconds = $dur, last_seen_at = $seen,
                    title = CASE WHEN length(title) = 0 THEN $title ELSE title END
                WHERE cinema_id = $cinema AND url = $url;
                """;
            update.Parameters.AddWithValue("$pos", positionSeconds);
            update.Parameters.AddWithValue("$dur", durationSeconds);
            update.Parameters.AddWithValue("$seen", DateTimeOffset.Now.ToString("O"));
            update.Parameters.AddWithValue("$title", title);
            update.Parameters.AddWithValue("$cinema", cinemaId);
            update.Parameters.AddWithValue("$url", url);
            if (update.ExecuteNonQuery() > 0)
            {
                return;
            }
        }

        var item = new FavoriteItem
        {
            CinemaId = cinemaId,
            Kind = kind,
            Title = title,
            Url = url,
            PositionSeconds = positionSeconds,
            DurationSeconds = durationSeconds,
            AddedAt = DateTimeOffset.Now,
            LastSeenAt = DateTimeOffset.Now
        };
        Upsert(item);
        using var mark = _connection.CreateCommand();
        mark.CommandText = "UPDATE favorites SET auto_tracked = 1 WHERE cinema_id = $cinema AND url = $url;";
        mark.Parameters.AddWithValue("$cinema", cinemaId);
        mark.Parameters.AddWithValue("$url", url);
        mark.ExecuteNonQuery();
    }

    // --- Группы каналов ---

    /// <summary>Список групп кинотеатра в порядке отображения.</summary>
    public List<ChannelGroup> Groups(string cinemaId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, cinema_id, name, sort_order
            FROM channel_groups
            WHERE cinema_id = $cinema
            ORDER BY sort_order ASC, id ASC;
            """;
        command.Parameters.AddWithValue("$cinema", cinemaId);

        var result = new List<ChannelGroup>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ChannelGroup
            {
                Id = reader.GetInt64(0),
                CinemaId = reader.GetString(1),
                Name = reader.GetString(2),
                SortOrder = reader.GetInt32(3)
            });
        }
        return result;
    }

    /// <summary>Создать группу; если такая уже есть — вернуть её id.</summary>
    public long UpsertGroup(string cinemaId, string name)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO channel_groups (cinema_id, name, sort_order)
            VALUES ($cinema, $name, (SELECT IFNULL(MAX(sort_order), -1) + 1 FROM channel_groups WHERE cinema_id = $cinema))
            ON CONFLICT(cinema_id, name) DO NOTHING;
            SELECT id FROM channel_groups WHERE cinema_id = $cinema AND name = $name;
            """;
        command.Parameters.AddWithValue("$cinema", cinemaId);
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    /// <summary>Записать новый порядок групп (перетаскивание).</summary>
    public void ReorderGroups(IEnumerable<long> orderedIds)
    {
        using var transaction = _connection.BeginTransaction();
        var order = 0;
        foreach (var id in orderedIds)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "UPDATE channel_groups SET sort_order = $sort WHERE id = $id;";
            command.Parameters.AddWithValue("$sort", order++);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void RemoveGroup(long groupId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE favorites SET group_id = NULL WHERE group_id = $id; DELETE FROM channel_groups WHERE id = $id;";
        command.Parameters.AddWithValue("$id", groupId);
        command.ExecuteNonQuery();
    }

    /// <summary>Каналы группы (или общий список, если groupId = null).</summary>
    public List<FavoriteItem> ChannelsInGroup(string cinemaId, long? groupId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = groupId is null
            ? """
              SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order
              FROM favorites
              WHERE cinema_id = $cinema AND kind = 0 AND group_id IS NULL
              ORDER BY pinned DESC, sort_order ASC, id ASC;
              """
            : """
              SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order
              FROM favorites
              WHERE cinema_id = $cinema AND kind = 0 AND group_id = $group
              ORDER BY pinned DESC, sort_order ASC, id ASC;
              """;
        command.Parameters.AddWithValue("$cinema", cinemaId);
        if (groupId is not null)
        {
            command.Parameters.AddWithValue("$group", groupId.Value);
        }
        return ReadAll(command);
    }

    /// <summary>ВСЕ избранные каналы кинотеатра, независимо от группы.</summary>
    public List<FavoriteItem> AllChannels(string cinemaId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order
            FROM favorites
            WHERE cinema_id = $cinema AND kind = 0
            ORDER BY group_id IS NOT NULL, pinned DESC, sort_order ASC, id ASC;
            """;
        command.Parameters.AddWithValue("$cinema", cinemaId);
        return ReadAll(command);
    }

    /// <summary>Переложить канал в группу (null — общий список).</summary>
    public void MoveToGroup(long itemId, long? groupId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE favorites SET group_id = $group WHERE id = $id;";
        command.Parameters.AddWithValue("$group", (object?)groupId ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", itemId);
        command.ExecuteNonQuery();
    }

    /// <summary>Закрепить/открепить элемент.</summary>
    public void SetPinned(long itemId, bool pinned)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE favorites SET pinned = $pinned WHERE id = $id;";
        command.Parameters.AddWithValue("$pinned", pinned ? 1 : 0);
        command.Parameters.AddWithValue("$id", itemId);
        command.ExecuteNonQuery();
    }

    /// <summary>Записать новый порядок элементов (drag & drop).</summary>
    public void Reorder(IEnumerable<long> orderedIds)
    {
        using var transaction = _connection.BeginTransaction();
        var order = 0;
        foreach (var id in orderedIds)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "UPDATE favorites SET sort_order = $sort WHERE id = $id;";
            command.Parameters.AddWithValue("$sort", order++);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Remove(long id)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM favorites WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Найти элемент избранного по адресу страницы.</summary>
    public FavoriteItem? FindByUrl(string cinemaId, string url)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, cinema_id, kind, title, url, poster_url, position_seconds, duration_seconds, added_at, last_seen_at, group_id, pinned, sort_order
            FROM favorites
            WHERE cinema_id = $cinema AND url = $url
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$cinema", cinemaId);
        command.Parameters.AddWithValue("$url", url);
        return ReadAll(command).FirstOrDefault();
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
                LastSeenAt = DateTimeOffset.Parse(reader.GetString(9)),
                GroupId = reader.IsDBNull(10) ? null : reader.GetInt64(10),
                Pinned = reader.GetInt32(11) != 0,
                SortOrder = reader.GetInt32(12)
            });
        }
        return result;
    }

    public void Dispose() => _connection.Dispose();
}
