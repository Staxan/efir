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
            MessageBox.Show(
                $"Непредвиденная ошибка: {args.Exception.Message}",
                "Efir",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };
    }
}
