using System.Windows;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class App : Application
{
    internal AppTheme StartupTheme { get; init; } = AppTheme.Auto;
    internal bool DuplicateInstance { get; init; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // ANCHOR THEME_STARTUP: apply the persisted theme before any window or modal prompt is created.
        ThemePresentation.InstallTitleBarPolicy();
        ThemePresentation.Apply(StartupTheme);
        ThemePresentation.InstallCompactStyles(this);
        if (DuplicateInstance)
        {
            AppDialogs.Show(null, L.Text("RclonewinleIsAlreadyRunningOpenTheAppUsing"), L.Text("Rclonewinle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }
        MainWindow window = new(e.Args.Contains("--autostart", StringComparer.Ordinal));
        MainWindow = window;
        await window.InitializeAsync();
    }
}
