using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Efir.Core;
using Efir.Storage;

namespace Efir.Controls;

/// <summary>
/// Шторка справа: громкость, недосмотренные фильмы, группы каналов.
/// Открывается правым кликом мыши, закрывается повторным правым кликом.
/// </summary>
public partial class Drawer : UserControl
{
    private LibraryRepository? _library;
    private string _cinemaId = "";
    private long? _currentGroupId;
    private List<FavoriteItem> _channels = new();
    private Point _dragStart;
    private FavoriteItem? _dragItem;
    private bool _dragging;

    public Drawer()
    {
        InitializeComponent();
    }

    /// <summary>Текущая открытая группа (null — общий список); новая запись падает в неё.</summary>
    public long? CurrentGroupId => _currentGroupId;

    /// <summary>Применить к репозиторию кинотеатру; подгружает данные.</summary>
    public void Bind(LibraryRepository library, string cinemaId)
    {
        _library = library;
        _cinemaId = cinemaId;
        Reload();
    }

    /// <summary>Перечитать данные из базы (после добавления в избранное и т.п.).</summary>
    public void Reload()
    {
        if (_library is null || string.IsNullOrEmpty(_cinemaId))
        {
            return;
        }

        var groups = _library.Groups(_cinemaId);
        var allGroups = new List<ChannelGroup> { new() { Id = 0, Name = "Все" } };
        allGroups.AddRange(groups);
        GroupList.ItemsSource = allGroups;

        var continueItems = _library.ContinueWatching();
        ContinueList.ItemsSource = continueItems.Select(i => new FavoriteRow
        {
            Id = i.Id,
            CinemaId = i.CinemaId,
            Title = i.Title,
            Url = i.Url,
            PositionSeconds = i.PositionSeconds,
            DurationSeconds = i.DurationSeconds
        }).ToList();

        _channels = _library.ChannelsInGroup(_cinemaId, _currentGroupId);
        ChannelList.ItemsSource = _channels;
    }

    // --- Громкость ---

    public event EventHandler<double>? VolumeChanged;
    public event EventHandler? MuteToggled;

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeLabel is not null)
        {
            VolumeLabel.Text = $"{(int)VolumeSlider.Value}%";
        }
        VolumeChanged?.Invoke(this, VolumeSlider.Value / 100.0);
    }

    private void OnMuteClick(object sender, RoutedEventArgs e) => MuteToggled?.Invoke(this, EventArgs.Empty);

    /// <summary>Крестик: закрыть шторку (обрабатывает окно-контейнер).</summary>
    public event EventHandler? CloseRequested;

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    // --- Недосмотренные ---

    public event EventHandler<FavoriteRow>? ItemOpened;

    private void OnContinueClick(object sender, MouseButtonEventArgs e)
    {
        if (ContinueList.SelectedItem is FavoriteRow row)
        {
            ItemOpened?.Invoke(this, row);
            e.Handled = true;
        }
    }

    private void OnChannelClick(object sender, MouseButtonEventArgs e)
    {
        if (ChannelList.SelectedItem is FavoriteItem item)
        {
            ItemOpened?.Invoke(this, new FavoriteRow
            {
                Id = item.Id,
                CinemaId = item.CinemaId,
                Title = item.Title,
                Url = item.Url,
                PositionSeconds = item.PositionSeconds,
                DurationSeconds = item.DurationSeconds
            });
            e.Handled = true;
        }
    }

    // --- Группы ---

    private void OnGroupClick(object sender, MouseButtonEventArgs e)
    {
        if (GroupList.SelectedItem is ChannelGroup group)
        {
            _currentGroupId = group.Id == 0 ? null : group.Id;
            Reload();
            e.Handled = true;
        }
    }

    private void OnAddGroupClick(object sender, RoutedEventArgs e)
    {
        // Ввод названия группы — минимальный диалог вводом в отдельном окне.
        var dlg = new Window
        {
            Title = "Новая группа",
            Width = 320,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this)
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        var input = new TextBox { FontSize = 14 };
        var ok = new Button { Content = "Добавить", Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
        ok.Click += (_, _) => { dlg.DialogResult = true; };
        panel.Children.Add(input);
        panel.Children.Add(ok);
        dlg.Content = panel;
        input.Loaded += (_, _) => input.Focus();

        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(input.Text) && _library is not null)
        {
            _library.UpsertGroup(_cinemaId, input.Text.Trim());
            Reload();
        }
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FavoriteItem item } || _library is null) return;
        _library.SetPinned(item.Id, !item.Pinned);
        Reload();
    }

    // --- Перетаскивание каналов ---

    private void OnChannelMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(ChannelList);
        _dragItem = (e.OriginalSource as FrameworkElement)?.DataContext as FavoriteItem;
        _dragging = false;
    }

    private void OnChannelMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(ChannelList);
        if (Math.Abs(pos.Y - _dragStart.Y) < 6 && !_dragging) return;

        _dragging = true;
        DragDrop.DoDragDrop(ChannelList, _dragItem, DragDropEffects.Move);
        _dragItem = null;
        _dragging = false;
    }

    private void OnChannelDrop(object sender, DragEventArgs e)
    {
        if (_library is null || e.Data.GetData(typeof(FavoriteItem)) is not FavoriteItem dropped) return;

        // Целевой элемент под курсором — вставляем перетаскиваемый перед ним.
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as FavoriteItem;
        var ordered = _channels.Select(c => c.Id).ToList();
        var from = ordered.IndexOf(dropped.Id);
        var to = target is null ? ordered.Count - 1 : ordered.IndexOf(target.Id);
        if (from < 0 || to < 0 || from == to) return;

        ordered.RemoveAt(from);
        ordered.Insert(to, dropped.Id);
        _library.Reorder(ordered);
        Reload();
    }
}
