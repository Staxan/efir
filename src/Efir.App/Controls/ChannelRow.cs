namespace Efir.Controls;

/// <summary>
/// Строка канала в списке «Все каналы» шторки.
/// </summary>
public sealed class ChannelRow
{
    public long Id { get; init; }
    public string CinemaId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Url { get; init; } = "";
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    /// <summary>Куда канал уже определён: «→ Новости» или «→ Все».</summary>
    public string GroupLabel { get; init; } = "";
}

/// <summary>Полезная нагрузка drag&amp;drop для переноса канала в группу.</summary>
public sealed record ChannelDrag(long Id, string Title);
