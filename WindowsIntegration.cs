using RcloneWinLE.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RcloneWinLE.Services;

public static class WindowsIntegration
{
    public static string WinFspVersion() => FindWinFspVersion() ?? L.Text("NotFound");

    public static string? FindWinFspVersion()
    {
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\WinFsp");
            if (key?.GetValue("InstallDir") is not string folder) continue;
            string dll = Path.Combine(folder, "bin", RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "winfsp-a64.dll" : Environment.Is64BitProcess ? "winfsp-x64.dll" : "winfsp-x86.dll");
            if (File.Exists(dll)) return FileVersionInfo.GetVersionInfo(dll).FileVersion ?? L.Text("InstalledVersionUnknown");
        }
        foreach (string programFiles in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            string dll = Path.Combine(programFiles, L.Text("Winfsp"), "bin", RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "winfsp-a64.dll" : Environment.Is64BitProcess ? "winfsp-x64.dll" : "winfsp-x86.dll");
            if (File.Exists(dll)) return FileVersionInfo.GetVersionInfo(dll).FileVersion ?? L.Text("InstalledVersionUnknown");
        }
        return null;
    }

    // ANCHOR WINFSP_UPDATE_CHECK: official stable release MSI build number, not the shortened tag.
    public const string WinFspReleasePage = "https://winfsp.dev/rel/";
    private static readonly HttpClient WinFspReleaseClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2 * 1024 * 1024
    };

    public static async Task<EngineUpdateInfo> CheckWinFspUpdateAsync(string installedVersion, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/winfsp/winfsp/releases/latest");
        request.Headers.UserAgent.ParseAdd("rcloneWinLE");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await WinFspReleaseClient.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException(L.Text("WizardUpdateVersionUnknown"));
        var versions = root.GetProperty("assets").EnumerateArray()
            .Select(asset => Regex.Match(asset.GetProperty("name").GetString() ?? string.Empty,
                @"^winfsp-(\d+\.\d+\.\d+)\.msi$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Where(match => match.Success).Select(match => match.Groups[1].Value).Distinct().ToArray();
        var installed = Regex.Match(installedVersion, @"^(\d+\.\d+\.\d+)(?:\.|$)", RegexOptions.CultureInvariant);
        if (versions.Length != 1 || !installed.Success || !Version.TryParse(installed.Groups[1].Value, out var current)
            || !Version.TryParse(versions[0], out var latest))
            throw new InvalidDataException(L.Text("WizardUpdateVersionUnknown"));
        return new(installedVersion, versions[0], latest.CompareTo(current) > 0);
    }

    public static void SetAutostart(bool enabled)
    {
        using RegistryKey run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (enabled)
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException(L.Text("ApplicationPathIsMissing"));
            run.SetValue("rcloneWinLE", "\"" + executable + "\" --autostart");
        }
        else run.DeleteValue("rcloneWinLE", throwOnMissingValue: false);
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https")
            throw new ArgumentException(L.Text("OnlyHttpsAddressesAreAllowed"), nameof(url));
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public static void OpenDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(L.Text("AnAbsolutePathIsRequired"), nameof(path));
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = false, ArgumentList = { path } });
    }
}
