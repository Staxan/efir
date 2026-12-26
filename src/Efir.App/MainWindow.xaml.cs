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
    private Controls.DrawerWindow? _drawerWindow;
    private bool _fullscreen;
    private long _lastDoubleClickAt;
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
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Профиль пользователя WebView2 — отдельный, чтобы не смешивать логины с браузером.
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Efir", "WebView2");

            // ВАЖНО: не передаём additionalBrowserArguments. В 1.3.1 я добавил туда
            // набор ключей Chromium (--disable-features=..., --autoplay-policy=...),
            // и WebView2 перестал грузить сайты: «ресурс не подключён». Безопаснее
            // оставить окружение полностью стандартным.
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataFolder);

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
                Title = $"Efir 1.4.0 — {_adapter.Info.Title} — {_lastTitle}";
            };

            Web.CoreWebView2.Navigate(_adapter.LoginUrl);
            UpdateFilterHighlight();
            RefreshFavorites();
            StartPositionTracking();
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
        // Если сайт не загрузился — показываем причину прямо в окне и в логе,
        // иначе пользователь видит только «страница не открывается».
        if (!e.IsSuccess)
        {
            ShowStatus($"Сайт не загрузился: {e.WebErrorStatus}");
            Log($"nav failed: {e.WebErrorStatus} url={_lastUrl}");
            return;
        }

        ShowStatus(string.Empty);
        if (_webReady)
        {
            RestoreFullscreenIfNeeded();
            _lastUrl = Web.CoreWebView2.Source;
            _lastTitle = Web.CoreWebView2.DocumentTitle;
            Title = $"Efir 1.4.0 — {_adapter.Info.Title} — {_lastTitle}";
            Log($"nav ok url={_lastUrl}");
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

    private void OnMenuClick(object sender, RoutedEventArgs e) => ToggleDrawer();

    // --- Правая панель: ресайз и сворачивание ---

    private bool _rightPanelCollapsed;
    private GridLength _rightWidthBeforeCollapse = new(320);

    private void OnCollapseRightPanelClick(object sender, RoutedEventArgs e) => SetRightPanelCollapsed(true);

    private void OnExpandRightPanelClick(object sender, RoutedEventArgs e) => SetRightPanelCollapsed(false);

    /// <summary>Ширина полоски, которая остаётся от свёрнутой панели под язычок разворота.</summary>
    private const double GutterWidth = 26;

    /// <summary>Свернуть/развернуть правую панель (избранное).</summary>
    private void SetRightPanelCollapsed(bool collapsed)
    {
        _rightPanelCollapsed = collapsed;

        if (collapsed)
        {
            if (RightColumn.Width.Value > GutterWidth + 40)
            {
                _rightWidthBeforeCollapse = RightColumn.Width;
            }

            // Колонку нельзя сжимать в 0: в ней живёт язычок разворота, иначе
            // панель невозможно вернуть — он оказывался нулевой ширины.
            RightColumn.Width = new GridLength(GutterWidth);
            RightPanel.Visibility = Visibility.Collapsed;
            RightSplitter.Visibility = Visibility.Collapsed;
            ExpandRightButton.Visibility = Visibility.Visible;
        }
        else
        {
            RightColumn.Width = _rightWidthBeforeCollapse.Value > GutterWidth + 40
                ? _rightWidthBeforeCollapse
                : new GridLength(320);
            RightPanel.Visibility = Visibility.Visible;
            RightSplitter.Visibility = Visibility.Visible;
            ExpandRightButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnAddFavoriteClick(object sender, RoutedEventArgs e)
    {
        var groupId = _drawerWindow?.Drawer.CurrentGroupId;
        AddCurrentToFavorites(groupId);
        var groupName = _drawerWindow?.Drawer.CurrentGroupName ?? "Все";
        ShowStatus($"Добавлено в «{groupName}»");
    }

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
        UpdateFilterHighlight();
        RefreshFavorites();
    }

    /// <summary>Подсвечивает активную кнопку фильтра избранного (каналы/фильмы/сериалы).</summary>
    private void UpdateFilterHighlight()
    {
        var accent = (System.Windows.Media.Brush)FindResource("Accent");
        var transparent = System.Windows.Media.Brushes.Transparent;
        var text = (System.Windows.Media.Brush)FindResource("Text");

        foreach (var (button, kind) in new[]
                 {
                     (FavChannelsButton, MediaKind.Channel),
                     (FavMoviesButton, MediaKind.Movie),
                     (FavSeriesButton, MediaKind.Series)
                 })
        {
            if (button is null) continue;
            var active = kind == _favFilter;
            button.Background = active ? accent : transparent;
            button.Foreground = active ? System.Windows.Media.Brushes.White : text;
            button.BorderThickness = active ? new Thickness(0) : new Thickness(1);
        }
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

    /// <summary>
    /// Одиночный клик по строке избранного = переход. Двойной клик убит,
    /// он проваливался в WebView2 и сайт запускал свой трейлер.
    /// </summary>
    private void OnFavoriteClick(object sender, MouseButtonEventArgs e)
    {
        if (FavoritesList.SelectedItem is not FavoriteRow row) return;
        e.Handled = true;
        NavigateTo(row.Url);
    }

    /// <summary>Добавить текущую страницу в избранное (вызывается из меню ПКМ).</summary>
    /// <summary>
    /// Добавить текущую страницу (канал/фильм) в избранное.
    /// Если открыта группа каналов — канал сразу падает в неё.
    /// </summary>
    private void AddCurrentToFavorites(long? groupId = null)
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
            LastSeenAt = DateTimeOffset.Now,
            GroupId = isChannel ? groupId : null
        };
        _library.Upsert(item);
        RefreshFavorites();
        _drawerWindow?.Drawer.Reload();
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
    private void OnGestureDetected(string gesture)
    {
        var action = _input.Resolve(gesture);
        if (action == ActionId.None)
        {
            return;
        }

        // Двойной клик приходит дважды: из JS (страница) и из WPF (окно).
        // Гасим дубль в пределах 250 мс, иначе полный экран включается/выключается
        // одним нажатием и окно уходит в неверное состояние.
        var now = Environment.TickCount64;
        if (gesture.EndsWith("LeftDouble", StringComparison.Ordinal) && now - _lastDoubleClickAt < 250)
        {
            return;
        }
        if (gesture.EndsWith("LeftDouble", StringComparison.Ordinal))
        {
            _lastDoubleClickAt = now;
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

    /// <summary>Правый клик по своим панелям тоже открывает шторку.</summary>
    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right)
        {
            ToggleDrawer();
        }
    }

    /// <summary>Показать/скрыть шторку и перечитать данные.</summary>
    /// <summary>
    /// Показать/скрыть шторку. Шторка — отдельное окно: WebView2 рисуется
    /// нативным HWND поверх WPF, поэтому внутри окна Efir её не видно.
    /// </summary>
    private void ToggleDrawer()
    {
        if (_drawerWindow is { IsVisible: true })
        {
            CloseDrawer();
        }
        else
        {
            OpenDrawer();
        }
    }

    /// <summary>
    /// Ленивое создание окна шторки: если что-то пойдёт не так, приложение
    /// всё равно запустится, а ошибка уйдёт в лог.
    /// </summary>
    private Controls.DrawerWindow? EnsureDrawerWindow()
    {
        if (_drawerWindow is not null) return _drawerWindow;

        try
        {
            var window = new Controls.DrawerWindow();
            window.Drawer.VolumeChanged += (_, v) => SetVolume(v);
            window.Drawer.MuteToggled += (_, _) => { _muted = !_muted; ApplyMute(); };
            window.Drawer.ItemOpened += (_, row) =>
            {
                NavigateTo(row.Url);

                // Возвращаем активацию главному окну: иначе канал стартует,
                // пока активно окно шторки, и полный экран/фокус теряются.
                Activate();
                RestoreFullscreenIfNeeded();
            };
            window.CloseRequested += (_, _) => CloseDrawer();
            window.Drawer.CloseRequested += (_, _) => CloseDrawer();
            window.Drawer.AddCurrentChannelRequested += (_, _) =>
            {
                AddCurrentToFavorites(window.Drawer.CurrentGroupId);
                ShowStatus($"Добавлено в «{window.Drawer.CurrentGroupName}»");
            };
            _drawerWindow = window;
        }
        catch (Exception ex)
        {
            Log($"drawer init failed: {ex}");
            ShowStatus($"Шторка недоступна: {ex.Message}");
        }

        return _drawerWindow;
    }

    private void OpenDrawer()
    {
        var window = EnsureDrawerWindow();
        if (window is null) return;

        // Owner назначаем только перед показом: WPF запрещает ставить Owner
        // окну, которое ещё ни разу не показывали (исключение в конструкторе).
        if (window.Owner is null)
        {
            window.Owner = this;
        }

        window.Drawer.Bind(_library, _adapter.Info.Id);
        Controls.ScreenPlacement.PlaceAtRight(this, window);
        window.Show();
        window.Activate();
        Log("drawer open");
    }

    private void CloseDrawer()
    {
        if (_drawerWindow is not { IsVisible: true }) return;
        _drawerWindow.Hide();
        Log("drawer close");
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
    /// JS-перехватчик внутри страницы. Слушает только колесо (с модификаторами и без) —
    /// обычные клики, средняя кнопка и правый клик НЕ перехватываются, иначе сайт
    /// кинотеатра перестаёт реагировать: каналы и фильмы не запускаются.
    /// </summary>
    private const string GestureScript = @"(function () {
  if (window.__efirHooked) return;
  window.__efirHooked = true;
  var send = function (g) { try { window.chrome.webview.postMessage('gesture:' + g); } catch (e) {} };

  document.addEventListener('wheel', function (e) {
    var p = '';
    if (e.ctrlKey) p += 'Ctrl+';
    if (e.altKey) p += 'Alt+';
    if (e.shiftKey) p += 'Shift+';
    send(p + (e.deltaY < 0 ? 'WheelUp' : 'WheelDown'));
  }, { capture: true, passive: true });

  // Двойной клик: только сам двойной клик (detail >= 2), обычный клик НЕ трогаем,
  // иначе сайт перестаёт открывать каналы и фильмы.
  document.addEventListener('dblclick', function (e) {
    send('LeftDouble');
  }, { capture: true, passive: true });

  // Правый клик: шторка. Слушаем mouseup: надёжнее contextmenu, который
  // сайт Kion может гасить своим обработчиком раньше нас.
  document.addEventListener('mouseup', function (e) {
    if (e.button === 2) {
      e.preventDefault();
      send('Right');
    }
  }, { capture: true });

  document.addEventListener('contextmenu', function (e) { e.preventDefault(); }, { capture: true });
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

        // В полном экране остаётся только плеер: панели и ручка ресайза скрыты.
        LeftPanel.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
        LeftColumn.Width = _fullscreen ? new GridLength(0) : new GridLength(230);
        RightSplitter.Visibility = _fullscreen || _rightPanelCollapsed
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (_fullscreen)
        {
            // Ширину панели запоминаем, чтобы вернуть её после выхода.
            if (RightColumn.Width.Value > 0)
            {
                _rightWidthBeforeCollapse = RightColumn.Width;
            }
            RightPanel.Visibility = Visibility.Collapsed;
            RightColumn.Width = new GridLength(0);
            ExpandRightButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            // Возврат к обычному режиму: панель восстанавливается в своё состояние
            // (свёрнута она была или нет — помним).
            RightPanel.Visibility = _rightPanelCollapsed ? Visibility.Collapsed : Visibility.Visible;
            RightColumn.Width = _rightPanelCollapsed
                ? new GridLength(GutterWidth)
                : (_rightWidthBeforeCollapse.Value > GutterWidth + 40
                    ? _rightWidthBeforeCollapse
                    : new GridLength(320));
            ExpandRightButton.Visibility = _rightPanelCollapsed
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (_fullscreen)
        {
            _windowBeforeFullscreen = new WindowStateSnapshot(
                WindowStyle, WindowState, Left, Top, Width, Height, ResizeMode);

            // Важно: НЕ выставляем координаты/размеры руками. Ручные Left/Top/Width
            // на двух мониторах давали окно на оба экрана. Достаточно убрать рамку
            // и развернуть окно — ОС сама развернёт его на ТЕКУЩИЙ монитор.
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else if (_windowBeforeFullscreen is { } snapshot)
        {
            // Возврат: сначала обычное состояние, потом рамка, потом геометрия.
            WindowState = WindowState.Normal;
            WindowStyle = snapshot.WindowStyle;
            ResizeMode = snapshot.ResizeMode;
            Left = snapshot.Left;
            Top = snapshot.Top;
            Width = snapshot.Width;
            Height = snapshot.Height;
            _windowBeforeFullscreen = null;
        }
    }


    // --- Учёт просмотра для «Недосмотрено» ---

    private System.Windows.Threading.DispatcherTimer? _positionTimer;

    /// <summary>
    /// Раз в 5 секунд спрашиваем у страницы позицию текущего видео и пишем её
    /// в локальную базу. Так любой просмотренный фильм/сериал сам появляется
    /// в «Недосмотрено» — без ручного добавления.
    /// </summary>
    private void StartPositionTracking()
    {
        _positionTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _positionTimer.Tick += async (_, _) => await TrackPositionAsync();
        _positionTimer.Start();
    }

    private async Task TrackPositionAsync()
    {
        if (!_webReady) return;

        try
        {
            var raw = await Web.CoreWebView2.ExecuteScriptAsync(
                "(function(){ var v = document.querySelector('video'); " +
                "if (!v || !v.duration || !isFinite(v.duration)) return ''; " +
                "return JSON.stringify([v.currentTime || 0, v.duration]); })()");

            // ExecuteScriptAsync возвращает JSON-строку, поэтому строку ответа
            // разворачиваем, а потом разбираем массив из двух чисел.
            var json = raw?.Trim().Trim('"').Replace("\\\"", "\"") ?? "";
            if (string.IsNullOrEmpty(json) || !json.StartsWith("[")) return;

            var parts = json.Trim('[', ']').Split(',');
            if (parts.Length < 2) return;

            var position = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
            var duration = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            if (position < 5 || duration < 60) return;

            var url = Web.CoreWebView2.Source;
            if (string.IsNullOrEmpty(url)) return;

            // Каналы (прямой эфир) в «Недосмотрено» не пишем.
            if (url.Contains("/tv", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("channel", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var title = Web.CoreWebView2.DocumentTitle;
            var kind = url.Contains("serial", StringComparison.OrdinalIgnoreCase) ||
                       url.Contains("series", StringComparison.OrdinalIgnoreCase)
                ? MediaKind.Series
                : MediaKind.Movie;

            _library.SaveWatched(_adapter.Info.Id, kind, title, url, position, duration);

            if (_drawerWindow is { IsVisible: true })
            {
                _drawerWindow.Drawer.Reload();
            }
        }
        catch
        {
            // Учёт просмотра не должен ломать воспроизведение.
        }
    }

    /// <summary>
    /// После перехода из шторки окно иногда выходило из полного экрана.
    /// Если полный экран был включён — возвращаем его.
    /// </summary>
    private void RestoreFullscreenIfNeeded()
    {
        if (!_fullscreen) return;
        if (WindowState == WindowState.Maximized && WindowStyle == WindowStyle.None) return;

        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
        Log("fullscreen re-applied");
    }

    /// <summary>Параметры окна до входа в полный экран.</summary>
    private sealed record WindowStateSnapshot(
        WindowStyle WindowStyle, WindowState WindowState,
        double Left, double Top, double Width, double Height, ResizeMode ResizeMode);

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
                // Тот же механизм, что и кнопкой: свернуть/развернуть панель избранного.
                SetRightPanelCollapsed(!_rightPanelCollapsed);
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
                if (action == ActionId.OpenCinemaMenu)
                {
                    // Правый клик: показать/скрыть шторку.
                    ToggleDrawer();
                    break;
                }
                switch (action)
                {
                    case ActionId.VolumeUp:
                        SetVolume(_volume + VolumeStep);
                        break;
                    case ActionId.VolumeDown:
                        SetVolume(_volume - VolumeStep);
                        break;
                    case ActionId.Mute:
                        _muted = !_muted;
                        ApplyMute();
                        break;
                    case ActionId.SeekForward:
                        _ = SeekAsync(SeekStepSeconds);
                        break;
                    case ActionId.SeekBackward:
                        _ = SeekAsync(-SeekStepSeconds);
                        break;
                    case ActionId.ResyncAudio:
                        _ = ResyncAsync();
                        break;
                    default:
                        // Эти жесты — не наша логика: отдаём клавишу странице кинотеатра.
                        DispatchKey(action switch
                        {
                            ActionId.ChannelNext => "PageDown",
                            ActionId.ChannelPrev => "PageUp",
                            ActionId.PictureInPicture => "i",
                            _ => "m"
                        });
                        break;
                }
                break;
        }
    }

    // --- Громкость: своя, поверх WebView2 ---

    private const double VolumeStep = 0.05;
    private const double SeekStepSeconds = 10;
    private double _volume = 1.0;
    private bool _muted;

    /// <summary>Установить громкость плеера (0..1) и показать её в статусе окна.</summary>
    private void SetVolume(double value)
    {
        _volume = Math.Clamp(value, 0, 1);
        _muted = _volume <= 0;
        ApplyVolume();
        ShowStatus(string.Empty);
        Log($"volume {Math.Round(_volume * 100)}%");
    }

    private void ApplyMute()
    {
        ApplyVolume();
        Log(_muted ? "mute on" : "mute off");
    }

    /// <summary>
    /// Применяет громкость ко всем медиа на странице и к самому WebView2.
    /// Работает и для <video> плеера кинотеатра, и для звука страницы в целом.
    /// </summary>
    private void ApplyVolume()
    {
        if (!_webReady) return;

        var js = _muted
            ? "document.querySelectorAll('video,audio').forEach(function(v){v.muted=true;});"
            : $"document.querySelectorAll('video,audio').forEach(function(v){{v.muted=false;v.volume={_volume.ToString(System.Globalization.CultureInfo.InvariantCulture)};}});";
        _ = Web.CoreWebView2.ExecuteScriptAsync(js);
    }

    /// <summary>Перемотка текущего видео на заданное число секунд.</summary>
    private async Task SeekAsync(double seconds)
    {
        if (!_webReady) return;

        var js = $@"(function(){{
            var v = document.querySelector('video');
            if (!v) return 'novideo';
            try {{ v.currentTime = Math.max(0, v.currentTime + ({seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)})); return 'ok'; }}
            catch (e) {{ return 'err:' + e.message; }}
        }})();";
        var result = await Web.CoreWebView2.ExecuteScriptAsync(js);
        Log($"seek {seconds}s -> {result}");
    }

    /// <summary>
    /// Ручная ресинхронизация звука и видео. Сброс currentTime на то же значение
    /// заставляет медиа-пайплайн пересчитать опорные метки и подтянуть отставание.
    /// </summary>
    private async Task ResyncAsync()
    {
        if (!_webReady) return;

        var js = @"(function(){
            var n = 0;
            document.querySelectorAll('video,audio').forEach(function(v){
                try { var t = v.currentTime; v.currentTime = t + 0.001; n++; } catch (e) {}
            });
            return n;
        })();";
        var result = await Web.CoreWebView2.ExecuteScriptAsync(js);
        Log($"resync -> {result}");
    }

    /// <summary>Отправить клавишу в страницу (для жестов, которые обрабатывает сайт).</summary>
    private void DispatchKey(string key)
    {
        if (!_webReady || string.IsNullOrEmpty(key)) return;

        _ = Web.CoreWebView2.ExecuteScriptAsync(
            $"window.dispatchEvent(new KeyboardEvent('keydown', {{key:'{key}', bubbles:true}}));" +
            $"document.activeElement && document.activeElement.dispatchEvent(new KeyboardEvent('keydown', {{key:'{key}', bubbles:true}}));");
    }
}
