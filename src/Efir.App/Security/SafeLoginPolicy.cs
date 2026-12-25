namespace Efir.Core;

/// <summary>
/// Правила безопасного входа в кинотеатр.
/// Вход выполняется вручную на родном сайте внутри WebView2 — как в обычном браузере.
/// </summary>
public static class SafeLoginPolicy
{
    /// <summary>
    /// Причина, по которой автоматический вход и реверс API недопустимы.
    /// </summary>
    public const string Rationale =
        "Приложение не хранит пароль от кинотеатра, не подменяет User-Agent и не " +
        "обращается к внутренним (приватным) API. Вход выполняется вручную на " +
        "официальной странице в WebView2, логин остаётся в профиле браузера.";

    /// <summary>
    /// Безопасный список URL, которые разрешено открывать: только домены кинотеатра
    /// и связанные с ним сервисы. Остальное блокируется.
    /// </summary>
    public static bool IsAllowedNavigation(ICinemaAdapter adapter, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme is not ("https" or "http"))
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        var baseHost = new Uri(adapter.Info.BaseUrl).Host.ToLowerInvariant();

        return host == baseHost || host.EndsWith("." + baseHost, StringComparison.Ordinal);
    }

    /// <summary>Открывать ли ссылки во внешнем браузере (всё, кроме домена кинотеатра).</summary>
    public static bool OpenExternally(ICinemaAdapter adapter, string url) =>
        !IsAllowedNavigation(adapter, url);
}
