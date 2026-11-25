using System.Windows;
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
        using Mutex mutex = new(true, @"Local\rcloneWinLE", out bool created);
        if (!created)
        {
            MessageBox.Show("rcloneWinLE läuft bereits. Öffne die Anwendung über das Symbol im Infobereich.", "rcloneWinLE", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }
        try
        {
            App app = new();
            app.InitializeComponent();
            return app.Run();
        }
        finally { mutex.ReleaseMutex(); }
    }
}
