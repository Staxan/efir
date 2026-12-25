using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Efir.Config;
using Efir.Core;
using Efir.Storage;
using Microsoft.Web.WebView2.Core;

namespace Efir;

/// <summary>
/// Элемент списка избранного для отображения в правой панели.
/// </summary>
public sealed class FavoriteRow : INotifyPropertyChanged
{
    public long Id { get; init; }
    public string CinemaId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Url { get; init; } = "";
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }

    /// <summary>Подпись прогресса: «1:23 / 45:00» или «не начат».</summary>
    public string ProgressLabel =>
        PositionSeconds <= 0
            ? "не начат"
            : DurationSeconds > 0
                ? $"{Format(PositionSeconds)} / {Format(DurationSeconds)}"
                : $"с позиции {Format(PositionSeconds)}";

    private static string Format(double seconds)
    {
        var total = (int)Math.Max(0, seconds);
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0 ? $"{h}:{m:D2}:{s:D2}" : $"{m}:{s:D2}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Главное окно Efir: выбор кинотеатра, WebView2 со штатным плеером,
/// локальное избранное и обработка настраиваемых жестов мыши.
/// </summary>
public partial class MainWindow : Window
{
    private readonly LibraryRepository _library;
    private readonly InputConfig _input;
    private readonly string _inputPath;
    private ICinemaAdapter _adapter = CinemaRegistry.All[0];
    private MediaKind _favFilter = MediaKind.Channel;
    private bool _webReady;
    private bool _fullscreen;
    private WindowStateSnapshot? _windowBeforeFullscreen;
    private string _lastUrl = "";
    private string _lastTitle = "";

    public MainWindow()
    {
        InitializeComponent();

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Efir");
        Directory.CreateDirectory(dataDir);

        _library = new LibraryRepository(Path.Combine(dataDir, "efir.db"));
        _inputPath = Path.Combine(dataDir, "input.json");
        _input = InputConfig.Load(_inputPath);

        CinemaList.ItemsSource = CinemaRegistry.All.Select(a => a.Info).ToList();
        Loaded += OnLoaded;
        Closed += (_, _) => _library.Dispose();
        PreviewKeyDown += OnWindowKeyDown;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Профиль пользователя WebView2 — отдельный, чтобы не смешивать логины с браузером.
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Efir", "WebView2");

            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null, userDataFolder: userDataFolder);

            await Web.EnsureCoreWebView2Async(environment);
            _webReady = true;

            Web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            Web.CoreWebView2.Settings.AreDevToolsEnabled = true;
            Web.CoreWebView2.Settings.IsWebMessageEnabled = true;
            Web.CoreWebView2.NavigationStarting += OnNavigationStarting;
            Web.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            Web.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            Web.CoreWebView2.DOMContentLoaded += async (_, _) =>
            {
                try { await Web.CoreWebView2.ExecuteScriptAsync(GestureScript); } catch { }
            };
            Web.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                try { await Web.CoreWebView2.ExecuteScriptAsync(GestureScript); } catch { }
            };
            Web.CoreWebView2.DocumentTitleChanged += (_, _) =>
            {
                _lastTitle = Web.CoreWebView2.DocumentTitle;
                Title = $"Efir 1.0.3 — {_adapter.Info.Title} — {_lastTitle}";
            };

            Web.CoreWebView2.Navigate(_adapter.LoginUrl);
            RefreshFavorites();
        }
        catch (Exception ex)
        {
            ShowStatus($"WebView2 недоступен: {ex.Message}");
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // Никаких внешних открытий и отмен: клиент должен показывать сайт целиком.
        // Если адрес не в домене кинотеатра — это не ошибка (SSO, CDN, платёжка),
        // поэтому просто пропускаем навигацию, а не выкидываем в браузер.
        _lastUrl = e.Uri;
        _lastTitle = string.IsNullOrEmpty(e.Uri) ? "" : _lastTitle;
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Всплывающие окна кинотеатра не открываем: адрес грузим в том же WebView2,
        // чтобы логин/сессия оставались в одном профиле.
        e.Handled = true;
        if (!string.IsNullOrEmpty(e.Uri))
        {
            Web.CoreWebView2.Navigate(e.Uri);
        }
    }

    private void OnWebNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        ShowStatus(string.Empty);
        if (_webReady)
        {
            _lastUrl = Web.CoreWebView2.Source;
            _lastTitle = Web.CoreWebView2.DocumentTitle;
            Title = $"Efir 1.0.3 — {_adapter.Info.Title} — {_lastTitle}";
            Log($"nav ok={e.IsSuccess} url={_lastUrl}");
        }
    }

    /// <summary>Простой лог в %AppData%\Efir\efir.log для диагностики на Windows.</summary>
    private static void Log(string line)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Efir");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "efir.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch
        {
            // Лог не критичен для работы.
        }
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // --- Навигация по разделам кинотеатра ---

    private void OnCinemaClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CinemaInfo info }) return;
        _adapter = CinemaRegistry.ById(info.Id);
        NavigateTo(_adapter.LoginUrl);
        RefreshFavorites();
    }

    private void OnLoginClick(object sender, RoutedEventArgs e) => NavigateTo(_adapter.LoginUrl);

    private void OnAddFavoriteClick(object sender, RoutedEventArgs e) => AddCurrentToFavorites();

    private void OnChannelsClick(object sender, RoutedEventArgs e) => NavigateTo(_adapter.ChannelsUrl);

    private void OnCatalogClick(object sender, RoutedEventArgs e) => NavigateTo(_adapter.CatalogUrl);

    private void OnSearchClick(object sender, RoutedEventArgs e) => NavigateTo(_adapter.SearchUrl(""));

    private void NavigateTo(string url)
    {
        if (_webReady)
        {
            Web.CoreWebView2.Navigate(url);
        }
    }

    // --- Воспроизведение и пауза ---

    /// <summary>
    /// Пауза. Если плеер кинотеатра умеет паузу (Okko) — нажимаем его паузу;
    /// если нет (Kion) — останавливаем воспроизведение и уходим в раздел каналов.
    /// </summary>
    private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (!_webReady) return;

        if (_adapter.Info.SupportsLivePause)
        {
            // Плеер кинотеатра сам умеет паузу — передаём нажатие пробелом.
            await Web.CoreWebView2.ExecuteScriptAsync(
                "window.dispatchEvent(new KeyboardEvent('keydown', {key:' ', code:'Space', bubbles:true}));" +
                "document.activeElement && document.activeElement.dispatchEvent(" +
                "new KeyboardEvent('keydown', {key:' ', code:'Space', bubbles:true}));");
        }
        else
        {
            // Kion: собственной паузы нет — останавливаем поток и выходим в каналы.
            await StopPlaybackAndExit();
        }
    }

    private async void OnBackToChannelsClick(object sender, RoutedEventArgs e) =>
        await StopPlaybackAndExit();

    private async Task StopPlaybackAndExit()
    {
        if (!_webReady) return;

        // Остановить все <video>: этот путь используется, только если кинотеатр не умеет паузу.
        await Web.CoreWebView2.ExecuteScriptAsync(
            "document.querySelectorAll('video').forEach(v => { try { v.pause(); } catch (e) {} });");

        NavigateTo(_adapter.ChannelsUrl);
    }

    // --- Избранное ---

    private void OnFavFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _favFilter = (MediaKind)int.Parse(tag);
        RefreshFavorites();
    }

    private void RefreshFavorites()
    {
        var items = _library.ByKind(_adapter.Info.Id, _favFilter);
        FavoritesList.ItemsSource = items.Select(i => new FavoriteRow
        {
            Id = i.Id,
            CinemaId = i.CinemaId,
            Title = i.Title,
            Url = i.Url,
            PositionSeconds = i.PositionSeconds,
            DurationSeconds = i.DurationSeconds
        }).ToList();
    }

    private void OnFavoriteDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FavoritesList.SelectedItem is not FavoriteRow row) return;
        NavigateTo(row.Url);
    }

    /// <summary>Добавить текущую страницу в избранное (вызывается из меню ПКМ).</summary>
    private void AddCurrentToFavorites()
    {
        if (!_webReady) return;
        var url = Web.CoreWebView2.Source;
        if (string.IsNullOrEmpty(url)) return;

        var isChannel = url.Contains("/tv", StringComparison.OrdinalIgnoreCase) ||
                        url.Contains("channel", StringComparison.OrdinalIgnoreCase);
        var item = new FavoriteItem
        {
            CinemaId = _adapter.Info.Id,
            Kind = isChannel ? MediaKind.Channel : MediaKind.Movie,
            Title = string.IsNullOrWhiteSpace(Web.CoreWebView2.DocumentTitle)
                ? url
                : Web.CoreWebView2.DocumentTitle,
            Url = url,
            AddedAt = DateTimeOffset.Now,
            LastSeenAt = DateTimeOffset.Now
        };
        _library.Upsert(item);
        RefreshFavorites();
        Log($"favorite added: {item.Kind} {item.Title}");
    }

    // --- Мышь: настраиваемые жесты ---
    //
    // ВАЖНО: события мыши над областями WebView2 НЕ доходят ни до WPF-окна, ни до
    // PreviewMouse-обработчиков — WebView2 забирает ввод себе. Поэтому жесты
    // обрабатываются: (1) в самом окне — для своих элементов (панели, кнопки),
    // (2) внутри страницы — через JS-перехватчик, который шлёт жесты обратно
    // через WebMessage. Оба пути ведут в один обработчик OnGestureDetected.

    /// <summary>Единая точка: распознанный жест → действие.</summary>
    /// <summary>Клавиатурные дубли: F11 — полный экран, Esc — выход, Пробел — пауза.</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F11:
                ToggleFullscreenMode();
                e.Handled = true;
                break;
            case Key.Escape when _fullscreen:
                ToggleFullscreenMode();
                e.Handled = true;
                break;
        }
    }

    private void OnGestureDetected(string gesture)
    {
        var action = _input.Resolve(gesture);
        if (action == ActionId.None)
        {
            return;
        }

        Log($"gesture {gesture} -> {action}");
        MouseInputRouter.Execute(action, this, ExecuteAction);
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Свои элементы окна: кнопки панелей, список избранного и т.п.
        var gesture = MouseInputRouter.DescribeButton(e.ChangedButton, e.ClickCount, Keyboard.Modifiers);
        OnGestureDetected(gesture);
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Колесо над своими элементами окна.
        var gesture = MouseInputRouter.DescribeWheel(e.Delta, Keyboard.Modifiers);
        if (_input.Resolve(gesture) == ActionId.None)
        {
            return;
        }

        OnGestureDetected(gesture);
        e.Handled = true;
    }

    /// <summary>
    /// JS-перехватчик внутри страницы: мышь над плеером/сайтом приходит сюда,
    /// а результат уходит в приложение через WebMessage. Слушатель ставится на
    /// каждый документ и «живёт» при SPA-навигации, поэтому вешаем на
    /// DocumentCreated и переподключаем при каждом переходе.
    /// </summary>
    private const string GestureScript = @"(function () {
  if (window.__efirHooked) return;
  window.__efirHooked = true;
  var send = function (gesture) { try { window.chrome.webview.postMessage('gesture:' + gesture); } catch (e) {} };

  function gestureOf(e, isWheel) {
    var prefix = '';
    if (e.ctrlKey) prefix += 'Ctrl+';
    if (e.altKey) prefix += 'Alt+';
    if (e.shiftKey) prefix += 'Shift+';
    if (isWheel) return prefix + (e.deltaY < 0 ? 'WheelUp' : 'WheelDown');
    var b = e.button === 0 ? 'Left' : (e.button === 1 ? 'Middle' : (e.button === 2 ? 'Right' : null));
    if (!b) return null;
    if (b === 'Left' && e.detail >= 2) b = 'LeftDouble';
    return prefix + b;
  }

  document.addEventListener('mousedown', function (e) {
    if (e.target && e.target.closest && e.target.closest('video')) {
      return; // на видео отдаём клик родному плееру
    }
    var g = gestureOf(e, false);
    if (g) send(g);
  }, true);

  document.addEventListener('wheel', function (e) {
    var g = gestureOf(e, true);
    if (!g) return;
    send(g);
    if (e.ctrlKey || e.altKey) e.preventDefault();
  }, { capture: true, passive: false });

  document.addEventListener('contextmenu', function (e) { e.preventDefault(); }, true);
})();";

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.TryGetWebMessageAsString() is { } message && message.StartsWith("gesture:"))
        {
            OnGestureDetected(message["gesture:".Length..]);
        }
    }

    /// <summary>Полноэкранный режим: панели скрываем, плеер — на весь экран.</summary>
    private void ToggleFullscreenMode()
    {
        _fullscreen = !_fullscreen;
        LeftPanel.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
        RightPanel.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
        LeftColumn.Width = _fullscreen ? new GridLength(0) : new GridLength(230);
        RightColumn.Width = _fullscreen ? new GridLength(0) : new GridLength(320);

        if (_fullscreen)
        {
            _windowBeforeFullscreen = new WindowStateSnapshot(
                WindowStyle, WindowState, Left, Top, Width, Height);
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
            Topmost = true;
        }
        else if (_windowBeforeFullscreen is { } snapshot)
        {
            Topmost = false;
            WindowStyle = snapshot.WindowStyle;
            WindowState = snapshot.WindowState;
            Left = snapshot.Left;
            Top = snapshot.Top;
            Width = snapshot.Width;
            Height = snapshot.Height;
            _windowBeforeFullscreen = null;
        }
    }

    /// <summary>Параметры окна до входа в полный экран.</summary>
    private sealed record WindowStateSnapshot(
        WindowStyle WindowStyle, WindowState WindowState,
        double Left, double Top, double Width, double Height);

    private void ExecuteAction(ActionId action)
    {
        switch (action)
        {
            case ActionId.Fullscreen:
                // Переключаем полноэкранный режим и прячем боковые панели:
                // в полном экране остаётся только плеер.
                ToggleFullscreenMode();
                break;

            case ActionId.PlayPause:
                OnPlayPauseClick(this, new RoutedEventArgs());
                break;
            case ActionId.ToggleFavorites:
                Visibility = Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                break;
            case ActionId.FavoriteAdd:
                AddCurrentToFavorites();
                break;
            case ActionId.ExitToChannels:
                _ = StopPlaybackAndExit();
                break;
            case ActionId.ChannelNext:
            case ActionId.ChannelPrev:
            case ActionId.SeekForward:
            case ActionId.SeekBackward:
            case ActionId.VolumeUp:
            case ActionId.VolumeDown:
            case ActionId.Mute:
            case ActionId.PictureInPicture:
            case ActionId.OpenCinemaMenu:
                // Жесты, которые требуют реального плеера, обрабатывает страница кинотеатра.
                var key = action switch
                {
                    ActionId.ChannelNext => "PageDown",
                    ActionId.ChannelPrev => "PageUp",
                    ActionId.SeekForward => "ArrowRight",
                    ActionId.SeekBackward => "ArrowLeft",
                    ActionId.VolumeUp => "ArrowUp",
                    ActionId.VolumeDown => "ArrowDown",
                    ActionId.Mute => "m",
                    _ => null
                };
                if (key is not null && _webReady)
                {
                    _ = Web.CoreWebView2.ExecuteScriptAsync(
                        $"window.dispatchEvent(new KeyboardEvent('keydown', {{key:'{key}', bubbles:true}}));");
                }
                break;
        }
    }
}
