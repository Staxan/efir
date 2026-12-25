using System.Windows;
using System.Windows.Input;

namespace Efir.Controls;

/// <summary>
/// Окно-контейнер для шторки. Шторка обязана быть отдельным окном:
/// WebView2 — нативный HWND, и WPF-элементы поверх него не видны
/// (airspace problem). Отдельное окно рисуется над WebView2.
/// </summary>
public sealed class DrawerWindow : Window
{
    public Drawer Drawer { get; }

    /// <summary>Правый клик внутри шторки = закрыть.</summary>
    public event EventHandler? CloseRequested;

    public DrawerWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 380;
        Height = 600;
        Background = System.Windows.Media.Brushes.Black;
        UseLayoutRounding = true;

        Drawer = new Drawer();
        Content = Drawer;

        PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        };
    }
}
