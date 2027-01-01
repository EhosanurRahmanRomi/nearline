using System.Threading;
using System.Windows;

namespace Nearline.Desktop;

public partial class App : Application
{
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--version"])
        {
            Console.WriteLine(typeof(App).Assembly.GetName().Version?.ToString(3));
            Shutdown();
            return;
        }
        _instance = new Mutex(true, @"Local\Nearline-Desktop-1", out var ownsInstance);
        if (!ownsInstance)
        {
            MessageBox.Show("Nearline is already open on this PC.", "Nearline", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
