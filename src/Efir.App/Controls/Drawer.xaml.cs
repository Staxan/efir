using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    private ChannelGroup? _dragGroup;
    private ChannelRow? _dragChannelFromAll;

    public Drawer()
    {
        InitializeComponent();
    }

    /// <summary>Текущая открытая группа (null — общий список); новая запись падает в неё.</summary>
    public long? CurrentGroupId => _currentGroupId;

    /// <summary>Название открытой группы — показывается у кнопки добавления.</summary>
    public string CurrentGroupName
    {
        get
        {
            if (_currentGroupId is null || _library is null) return "Все";
            return _library.Groups(_cinemaId).FirstOrDefault(g => g.Id == _currentGroupId)?.Name ?? "Все";
        }
    }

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
        var allGroups = new List<ChannelGroup> { new() { Id = 0, Name = "Все", IsActive = _currentGroupId is null } };
        allGroups.AddRange(groups.Select(g => new ChannelGroup
        {
            Id = g.Id, CinemaId = g.CinemaId, Name = g.Name, SortOrder = g.SortOrder,
            IsActive = _currentGroupId == g.Id
        }));
        GroupList.ItemsSource = allGroups;

        var continueItems = _library.ContinueWatching(_cinemaId);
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

        // Все избранные каналы — источник для перетаскивания в группы.
        var allChannels = _library.AllChannels(_cinemaId);
        var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);
        AllChannelsList.ItemsSource = allChannels.Select(c => new ChannelRow
        {
            Id = c.Id,
            CinemaId = c.CinemaId,
            Title = c.Title,
            Url = c.Url,
            PositionSeconds = c.PositionSeconds,
            DurationSeconds = c.DurationSeconds,
            GroupLabel = c.GroupId is { } gid && groupNames.TryGetValue(gid, out var name)
                ? $"→ {name}"
                : "→ Все"
        }).ToList();
    }

    // --- Громкость ---

    public event EventHandler<double>? VolumeChanged;
    public event EventHandler? MuteToggled;

    /// <summary>
    /// Колесо мыши в шторке. Над лентой «не досмотрено» и над плашками групп —
    /// прокрутка по горизонтали; над списком каналов — обычная вертикальная.
    /// </summary>
    private void OnDrawerWheel(object sender, MouseWheelEventArgs e)
    {
        var position = e.GetPosition(this);

        if (IsWithin(ContinueList, position))
        {
            ScrollHorizontal(ContinueList, e.Delta);
            e.Handled = true;
            return;
        }

        if (IsWithin(GroupList, position))
        {
            ScrollHorizontal(GroupList, e.Delta);
            e.Handled = true;
        }
    }

    /// <summary>Попадает ли точка (в координатах шторки) в элемент.</summary>
    private bool IsWithin(FrameworkElement element, Point pointInDrawer)
    {
        if (element.ActualWidth <= 0) return false;

        var topLeft = element.TranslatePoint(new Point(0, 0), this);
        return pointInDrawer.X >= topLeft.X && pointInDrawer.X <= topLeft.X + element.ActualWidth &&
               pointInDrawer.Y >= topLeft.Y && pointInDrawer.Y <= topLeft.Y + element.ActualHeight;
    }

    /// <summary>Прокрутить горизонтальную ленту.</summary>
    private static void ScrollHorizontal(ItemsControl list, int delta)
    {
        var scroll = FindScrollViewer(list);
        if (scroll is null) return;

        scroll.ScrollToHorizontalOffset(
            scroll.HorizontalOffset - Math.Sign(delta) * 60);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            var nested = FindScrollViewer(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        // Колесо над индикатором громкости меняет её, как и перетаскивание.
        VolumeSlider.Value = Math.Clamp(
            VolumeSlider.Value + (e.Delta > 0 ? 5 : -5), VolumeSlider.Minimum, VolumeSlider.Maximum);
        e.Handled = true;
    }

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

    private void OnGroupMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(GroupList);
        _dragGroup = (e.OriginalSource as FrameworkElement)?.DataContext as ChannelGroup;
    }

    private void OnGroupMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragGroup is null || _dragGroup.Id == 0 || e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(GroupList);
        if (Math.Abs(pos.X - _dragStart.X) < 6) return;

        var item = _dragGroup;
        _dragGroup = null;
        DragDrop.DoDragDrop(GroupList, item, DragDropEffects.Move);
    }

    private void OnGroupDrop(object sender, DragEventArgs e)
    {
        if (_library is null || e.Data.GetData(typeof(ChannelGroup)) is not ChannelGroup dropped) return;

        var target = (e.OriginalSource as FrameworkElement)?.DataContext as ChannelGroup;
        var ordered = _library.Groups(_cinemaId).Select(g => g.Id).ToList();
        var from = ordered.IndexOf(dropped.Id);
        var to = target is null || target.Id == 0 ? 0 : ordered.IndexOf(target.Id);
        if (from < 0 || to < 0 || from == to) return;

        ordered.RemoveAt(from);
        ordered.Insert(to, dropped.Id);
        _library.ReorderGroups(ordered);
        Reload();
    }

    /// <summary>
    /// «+» перед группами: добавить текущий (играющий) канал в открытую группу.
    /// Основной надёжный способ — не зависит от drag&amp;drop.
    /// </summary>
    public event EventHandler? AddCurrentChannelRequested;

    private void OnAddCurrentChannelClick(object sender, RoutedEventArgs e) =>
        AddCurrentChannelRequested?.Invoke(this, EventArgs.Empty);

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

    private void OnAllChannelMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(AllChannelsList);
        _dragChannelFromAll = (e.OriginalSource as FrameworkElement)?.DataContext as ChannelRow;
    }

    private void OnAllChannelMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragChannelFromAll is null || e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(AllChannelsList);
        if (Math.Abs(pos.Y - _dragStart.Y) < 6) return;

        var row = _dragChannelFromAll;
        _dragChannelFromAll = null;
        DragDrop.DoDragDrop(AllChannelsList, new ChannelDrag(row.Id, row.Title), DragDropEffects.Move);
    }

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
        if (_library is null) return;

        // Перетащили из «Все каналы» — перекладываем канал в открытую группу.
        if (e.Data.GetData(typeof(ChannelDrag)) is ChannelDrag drag)
        {
            _library.MoveToGroup(drag.Id, _currentGroupId);
            Reload();
            return;
        }

        if (e.Data.GetData(typeof(FavoriteItem)) is not FavoriteItem dropped) return;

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
