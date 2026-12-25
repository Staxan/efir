namespace Efir.Core;

/// <summary>
/// Кинотеатр, который умеет подключать адаптер.
/// </summary>
public sealed class CinemaInfo
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    /// <summary>Умеет ли собственный плеер кинотеатра паузу на эфирных каналах.</summary>
    public bool SupportsLivePause { get; init; }
    /// <summary>Подсказка для пользователя о поведении паузы.</summary>
    public string PauseHint { get; init; } = "";
}
