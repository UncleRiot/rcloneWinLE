using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RcloneWinLE.Services;

public static class WindowsIntegration
{
    public static string WinFspVersion()
    {
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\WinFsp");
            if (key?.GetValue("InstallDir") is not string folder) continue;
            string dll = Path.Combine(folder, "bin", RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "winfsp-a64.dll" : Environment.Is64BitProcess ? "winfsp-x64.dll" : "winfsp-x86.dll");
            if (File.Exists(dll)) return FileVersionInfo.GetVersionInfo(dll).FileVersion ?? "Installiert (Version unbekannt)";
        }
        foreach (string programFiles in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            string dll = Path.Combine(programFiles, "WinFsp", "bin", RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "winfsp-a64.dll" : Environment.Is64BitProcess ? "winfsp-x64.dll" : "winfsp-x86.dll");
            if (File.Exists(dll)) return FileVersionInfo.GetVersionInfo(dll).FileVersion ?? "Installiert (Version unbekannt)";
        }
        return "Nicht gefunden";
    }

    public static void SetAutostart(bool enabled)
    {
        using RegistryKey run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (enabled)
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("App-Pfad fehlt.");
            run.SetValue("rcloneWinLE", "\"" + executable + "\" --autostart");
        }
        else run.DeleteValue("rcloneWinLE", throwOnMissingValue: false);
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https")
            throw new ArgumentException("Nur HTTPS-Adressen sind zulässig.", nameof(url));
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public static void OpenDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Absoluter Pfad erforderlich.", nameof(path));
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = false, ArgumentList = { path } });
    }
}
