namespace Efir.Core;

/// <summary>
/// Тип содержимого в локальной библиотеке.
/// </summary>
public enum MediaKind
{
    Channel = 0,
    Movie = 1,
    Series = 2
}

/// <summary>
/// Элемент локального избранного: канал, фильм или сериал.
/// Данные принадлежат только приложению и не синхронизируются с кинотеатром.
/// </summary>
public sealed class FavoriteItem
{
    public long Id { get; set; }
    public string CinemaId { get; set; } = "";
    public MediaKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string? PosterUrl { get; set; }
    /// <summary>Позиция просмотра в секундах, 0 если не начинался.</summary>
    public double PositionSeconds { get; set; }
    /// <summary>Продолжительность в секундах, 0 если неизвестна.</summary>
    public double DurationSeconds { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.Now;
    /// <summary>Группа каналов, null — общий список избранного.</summary>
    public long? GroupId { get; set; }
    /// <summary>Закреплённый элемент — показывается первым.</summary>
    public bool Pinned { get; set; }
    /// <summary>Порядок отображения (перетаскивание мышью).</summary>
    public int SortOrder { get; set; }
}
