namespace Efir.Core;

/// <summary>
/// Адаптер кинотеатра: адреса разделов и правила поведения.
/// Воспроизведение всегда идёт штатным плеером кинотеатра — мы только навигируем.
/// </summary>
public interface ICinemaAdapter
{
    CinemaInfo Info { get; }

    /// <summary>Страница входа/профиля.</summary>
    string LoginUrl { get; }

    /// <summary>Раздел с эфирными каналами.</summary>
    string ChannelsUrl { get; }

    /// <summary>Каталог фильмов и сериалов.</summary>
    string CatalogUrl { get; }

    /// <summary>Страница поиска.</summary>
    string SearchUrl(string query);

    /// <summary>Как ведёт себя пауза на эфире в этом кинотеатре.</summary>
    string PauseBehavior { get; }
}

public abstract class CinemaAdapterBase : ICinemaAdapter
{
    public abstract CinemaInfo Info { get; }
    public abstract string LoginUrl { get; }
    public abstract string ChannelsUrl { get; }
    public abstract string CatalogUrl { get; }
    public abstract string SearchUrl(string query);

    public string PauseBehavior =>
        Info.SupportsLivePause
            ? "Пауза и продолжение поддерживаются собственным плеером кинотеатра."
            : "Собственной паузы на эфире нет: приложение останавливает воспроизведение и уводит в раздел каналов, вернуться можно из избранного.";
}

/// <summary>
/// Адаптер Okko. Плеер кинотеатра умеет паузу и продолжение на эфирных каналах.
/// </summary>
public sealed class OkkoAdapter : CinemaAdapterBase
{
    public override CinemaInfo Info { get; } = new()
    {
        Id = "okko",
        Title = "Okko",
        BaseUrl = "https://okko.tv",
        SupportsLivePause = true,
        PauseHint = "Пауза на эфире поддерживается плеером Okko."
    };

    public override string LoginUrl => "https://okko.tv/";
    public override string ChannelsUrl => "https://okko.tv/tv";
    public override string CatalogUrl => "https://okko.tv/movie";
    public override string SearchUrl(string query) =>
        $"https://okko.tv/search?q={Uri.EscapeDataString(query)}";
}

/// <summary>
/// Адаптер Kion. Паузы на эфирных каналах у плеера нет:
/// выход из эфира = стоп воспроизведения и переход в раздел каналов.
/// </summary>
public sealed class KionAdapter : CinemaAdapterBase
{
    public override CinemaInfo Info { get; } = new()
    {
        Id = "kion",
        Title = "Kion",
        BaseUrl = "https://kion.ru",
        SupportsLivePause = false,
        PauseHint = "На эфире пауза недоступна — приложение остановит поток и откроет каналы."
    };

    public override string LoginUrl => "https://kion.ru/";
    public override string ChannelsUrl => "https://kion.ru/tv";
    public override string CatalogUrl => "https://kion.ru/film";
    public override string SearchUrl(string query) =>
        $"https://kion.ru/search?q={Uri.EscapeDataString(query)}";
}

/// <summary>Реестр доступных кинотеатров.</summary>
public static class CinemaRegistry
{
    public static IReadOnlyList<ICinemaAdapter> All { get; } = new ICinemaAdapter[]
    {
        new OkkoAdapter(),
        new KionAdapter()
    };

    public static ICinemaAdapter ById(string id) =>
        All.FirstOrDefault(a => a.Info.Id == id)
        ?? throw new KeyNotFoundException($"Кинотеатр не найден: {id}");
}
