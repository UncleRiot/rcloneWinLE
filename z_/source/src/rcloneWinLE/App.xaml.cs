using System.Windows;

namespace RcloneWinLE;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        MainWindow window = new(e.Args.Contains("--autostart", StringComparer.Ordinal));
        MainWindow = window;
        window.Show();
    }
}
