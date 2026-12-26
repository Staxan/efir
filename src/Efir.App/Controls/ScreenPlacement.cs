using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Efir.Controls;

/// <summary>
/// Позиционирование окна шторки по РЕАЛЬНОМУ монитору окна Efir.
/// WPF-свойства Left/Top при развёрнутом окне на двух мониторах дают
/// координаты виртуального экрана — отсюда шторка уезжала на второй монитор.
/// Здесь берём Win32-прямоугольник окна и рабочую область его монитора.
/// </summary>
public static class ScreenPlacement
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>
    /// Поставить окно <paramref name="drawer"/> у правого края окна <paramref name="owner"/>,
    /// не выходя за пределы его монитора.
    /// </summary>
    public static void PlaceAtRight(Window owner, Window drawer)
    {
        var ownerHandle = new WindowInteropHelper(owner).Handle;
        if (ownerHandle == IntPtr.Zero || !GetWindowRect(ownerHandle, out var rect))
        {
            return;
        }

        // Рабочая область монитора, на котором находится окно Efir.
        var monitor = MonitorFromWindow(ownerHandle, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        var work = GetMonitorInfo(monitor, ref info) ? info.rcWork : rect;

        // Переводим физические пиксели в DIP (учитываем масштаб Windows).
        var source = PresentationSource.FromVisual(owner);
        var scale = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var origin = scale.Transform(new Point(work.Left, work.Top));
        var corner = scale.Transform(new Point(work.Right, work.Bottom));
        var ownerCorner = scale.Transform(new Point(rect.Right, rect.Bottom));
        var ownerTopLeft = scale.Transform(new Point(rect.Left, rect.Top));

        var workWidth = corner.X - origin.X;
        var workHeight = corner.Y - origin.Y;

        drawer.Width = Math.Min(380, workWidth * 0.4);
        drawer.Height = Math.Max(320, workHeight - 40);

        // Правый край шторки — правый край окна Efir, но не дальше монитора.
        var right = Math.Min(ownerCorner.X, corner.X);
        drawer.Left = Math.Max(origin.X, right - drawer.Width);
        drawer.Top = Math.Max(origin.Y, ownerTopLeft.Y + 20);
    }
}
