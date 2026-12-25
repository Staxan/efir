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
            case ActionId.Fullscreen:
                window.WindowStyle = window.WindowStyle == WindowStyle.None
                    ? WindowStyle.SingleBorderWindow
                    : WindowStyle.None;
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
                break;
            default:
                onHandled?.Invoke(action);
                break;
        }
    }
}
