using System.Windows;

namespace Efir;

/// <summary>
/// Точка входа приложения Efir.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;

            // Показываем и внешнее, и внутреннее исключение — иначе причину
            // (например, падение в конструкторе окна) не видно.
            var inner = args.Exception.InnerException;
            var text = $"Непредвиденная ошибка: {args.Exception.Message}";
            if (inner is not null)
            {
                text += $"{Environment.NewLine}{Environment.NewLine}Причина: {inner.GetType().Name}: {inner.Message}";
            }
            text += $"{Environment.NewLine}{Environment.NewLine}{args.Exception.StackTrace}";

            MessageBox.Show(text, "Efir", MessageBoxButton.OK, MessageBoxImage.Error);
        };
    }
}
