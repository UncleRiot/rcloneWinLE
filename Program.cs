using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        int? controlResult = WindowsMountHost.TryHandleControlCommand(args);
        if (controlResult.HasValue) return controlResult.Value;
        if (args is ["--supply-config-key"])
        {
            string? key = Environment.GetEnvironmentVariable("RCLONEWINLE_NEW_CONFIG_KEY");
            if (string.IsNullOrEmpty(key)) return 2;
            // Invoked only by the encryption subprocess with stdout redirected by rclone.
            using var output = new StreamWriter(Console.OpenStandardOutput());
            output.WriteLine(key);
            return 0;
        }
        // ANCHOR LOCALIZATION_STARTUP: choose the saved language before constructing any WPF view.
        var data = DataRootArgument.Resolve(args, AppContext.BaseDirectory);
        AppPaths.DataOverride = data.Root;
        AppPaths.ForeignData = data.Foreign;
        if (data.InvalidPath is null) AppPaths.PointerDirectory = DataRootArgument.Anchor(args, AppContext.BaseDirectory);
        AppSettings startupSettings;
        try { startupSettings = new SettingsStore(new AppPaths().StartupSettingsFile).Load(); }
        catch (Exception) { startupSettings = new AppSettings { Language = L.NormalizeSelection(null) }; } // Main window reports the original error.
        L.Select(startupSettings.Language);
        using Mutex mutex = new(true, @"Local\rcloneWinLE", out bool created);
        try
        {
            App app = new() { StartupTheme = startupSettings.Theme, DuplicateInstance = !created, InvalidDataFolder = data.InvalidPath };
            app.InitializeComponent();
            return app.Run();
        }
        finally { if (created) mutex.ReleaseMutex(); }
    }
}
