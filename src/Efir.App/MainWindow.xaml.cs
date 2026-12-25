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

            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null, userDataFolder: userDataFolder);

            await Web.EnsureCoreWebView2Async(environment);
            _webReady = true;

            Web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            Web.CoreWebView2.Settings.AreDevToolsEnabled = true;
            Web.CoreWebView2.NavigationStarting += OnNavigationStarting;
            Web.CoreWebView2.NewWindowRequested += OnNewWindowRequested;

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
        if (_webReady && SafeLoginPolicy.OpenExternally(_adapter, e.Uri))
        {
            // Чужие домены не грузим внутри клиента — открываем в системном браузере.
            e.Cancel = true;
            MouseInputRouter.OpenExternal(e.Uri);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Никаких всплывающих окон кинотеатра: ссылки уходят в ту же вкладку.
        e.Handled = true;
        if (_webReady && SafeLoginPolicy.IsAllowedNavigation(_adapter, e.Uri))
        {
            Web.CoreWebView2.Navigate(e.Uri);
        }
        else
        {
            MouseInputRouter.OpenExternal(e.Uri);
        }
    }

    private void OnWebNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) =>
        ShowStatus(string.Empty);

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
            Title = Web.CoreWebView2.DocumentTitle,
            Url = url,
            AddedAt = DateTimeOffset.Now,
            LastSeenAt = DateTimeOffset.Now
        };
        _library.Upsert(item);
        RefreshFavorites();
    }

    // --- Мышь: настраиваемые жесты ---

    /// <summary>Определить, пришло ли событие от WebView2 (внутри страницы).</summary>
    private bool IsFromWebContent(object originalSource) =>
        originalSource is DependencyObject d && FindParent<Microsoft.Web.WebView2.Wpf.WebView2>(d) is not null;

    private static T? FindParent<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T target) return target;
            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var gesture = MouseInputRouter.DescribeButton(e.ChangedButton, e.ClickCount, Keyboard.Modifiers);
        var action = _input.Resolve(gesture);
        if (action == ActionId.None) return;

        // Жесты, работающие внутри области страницы (когда фокус у плеера), применяем тут же.
        if (IsFromWebContent(e.OriginalSource) || action is ActionId.Fullscreen or ActionId.ToggleFavorites)
        {
            MouseInputRouter.Execute(action, this, ExecuteAction);
        }
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var gesture = MouseInputRouter.DescribeWheel(e.Delta, Keyboard.Modifiers);
        var action = _input.Resolve(gesture);
        if (action == ActionId.None) return;

        MouseInputRouter.Execute(action, this, ExecuteAction);
        e.Handled = true;
    }

    private void ExecuteAction(ActionId action)
    {
        switch (action)
        {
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
