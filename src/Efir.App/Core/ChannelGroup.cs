namespace Efir.Core;

/// <summary>
/// Группа каналов в шторке (спорт, новости, кино...).
/// Создаётся пользователем, хранится локально.
/// </summary>
public sealed class ChannelGroup
{
    public long Id { get; set; }
    public string CinemaId { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    /// <summary>Активная (открытая) группа — для подсветки в шторке.</summary>
    public bool IsActive { get; set; }
}
