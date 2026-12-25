using System.Diagnostics;
using Efir.Config;
using System.Windows;
using System.Windows.Input;

namespace Efir.Core;

/// <summary>
/// Обрабатывает жесты мыши внутри окна и переводит их в действия приложения.
/// Жесты: Left, LeftDouble, Right, Middle, WheelUp, WheelDown и модификаторы Ctrl/Alt.
/// </summary>
public static class MouseInputRouter
{
    /// <summary>Собрать строку жеста по нажатию кнопки мыши.</summary>
    public static string DescribeButton(MouseButton button, int clickCount, ModifierKeys modifiers)
    {
        var name = button switch
        {
            MouseButton.Left => "Left",
            MouseButton.Right => "Right",
            MouseButton.Middle => "Middle",
            _ => "None"
        };

        if (name == "Left" && clickCount >= 2)
        {
            name = "LeftDouble";
        }

        return Prefix(modifiers) + name;
    }

    /// <summary>Собрать строку жеста по прокрутке колеса.</summary>
    public static string DescribeWheel(int delta, ModifierKeys modifiers)
    {
        var direction = delta > 0 ? "WheelUp" : "WheelDown";
        return Prefix(modifiers) + direction;
    }

    private static string Prefix(ModifierKeys modifiers)
    {
        var prefix = "";
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            prefix += "Ctrl+";
        }
        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            prefix += "Alt+";
        }
        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            prefix += "Shift+";
        }
        return prefix;
    }

    /// <summary>Открыть внешний URL в системном браузере.</summary>
    public static void OpenExternal(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Внешний браузер недоступен — молча игнорируем.
        }
    }

    /// <summary>Применить действие к окну, если назначено.</summary>
    public static void Execute(ActionId action, Window window, Action<ActionId>? onHandled = null)
    {
        switch (action)
        {
            case ActionId.None:
                return;
            default:
                onHandled?.Invoke(action);
                break;
        }
    }

    /// <summary>
    /// Полноэкранный режим: боковые панели скрываются, рамка убирается,
    /// окно занимает весь монитор. Повторный вызов возвращает всё обратно.
    /// </summary>
    private static void ToggleFullscreen(Window window)
    {
        var state = FullscreenState.GetValue(window);
        if (state == null)
        {
            state = new FullscreenState
            {
                WindowStyle = window.WindowStyle,
                WindowState = window.WindowState
            };
            state.Left = window.Left;
            state.Top = window.Top;
            state.Width = window.Width;
            state.Height = window.Height;
            FullscreenState.SetValue(window, state);

            window.WindowStyle = WindowStyle.None;
            window.WindowState = WindowState.Normal;
            window.Left = SystemParameters.VirtualScreenLeft;
            window.Top = SystemParameters.VirtualScreenTop;
            window.Width = SystemParameters.VirtualScreenWidth;
            window.Height = SystemParameters.VirtualScreenHeight;
            window.Topmost = true;
        }
        else
        {
            window.Topmost = false;
            window.WindowStyle = state.WindowStyle;
            window.WindowState = state.WindowState;
            window.Left = state.Left;
            window.Top = state.Top;
            window.Width = state.Width;
            window.Height = state.Height;
            FullscreenState.SetValue(window, null);
        }
    }
}

/// <summary>
/// Сохраняет параметры окна до входа в полный экран, чтобы вернуть их при выходе.
/// </summary>
internal sealed class FullscreenState
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, FullscreenState> Map = new();

    public WindowStyle WindowStyle { get; set; }
    public WindowState WindowState { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    public static FullscreenState? GetValue(Window window) =>
        Map.TryGetValue(window, out var state) ? state : null;

    public static void SetValue(Window window, FullscreenState? state)
    {
        Map.Remove(window);
        if (state is not null)
        {
            Map.Add(window, state);
        }
    }
}
