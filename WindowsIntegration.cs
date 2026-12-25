using RcloneWinLE.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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

    private static async Task<JsonDocument> ReadWinFspReleaseAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/winfsp/winfsp/releases/latest");
        request.Headers.UserAgent.ParseAdd("rcloneWinLE");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await WinFspReleaseClient.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (json.RootElement.GetProperty("draft").GetBoolean() || json.RootElement.GetProperty("prerelease").GetBoolean())
        {
            json.Dispose();
            throw new InvalidDataException(L.Text("WizardUpdateVersionUnknown"));
        }
        return json;
    }

    // ANCHOR WINFSP_INSTALL: only after the user agreed. The MSI comes from the official
    // release, must match its published SHA-256, and Windows asks for admin rights.
    public static async Task<string> DownloadWinFspInstallerAsync(string directory, CancellationToken ct)
    {
        using var json = await ReadWinFspReleaseAsync(ct).ConfigureAwait(false);
        var assets = json.RootElement.GetProperty("assets").EnumerateArray()
            .Where(a => Regex.IsMatch(a.GetProperty("name").GetString() ?? "", @"^winfsp-\d+\.\d+\.\d+\.msi$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
        if (assets.Length != 1) throw new InvalidDataException(L.Text("WizardUpdateVersionUnknown"));
        string url = assets[0].GetProperty("browser_download_url").GetString() ?? "";
        string digest = assets[0].TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
        if (!url.StartsWith("https://github.com/winfsp/winfsp/releases/download/", StringComparison.Ordinal) ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException(L.Text("WinFspUnverified"));
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 64 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("rcloneWinLE");
        byte[] bytes = await client.GetByteArrayAsync(url, ct).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.Text("WinFspUnverified"));
        string path = Path.Combine(directory, "winfsp-" + Guid.NewGuid().ToString("N") + ".msi");
        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
        return path;
    }

    public static async Task RunWinFspInstallerAsync(string path, CancellationToken ct)
    {
        string msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        using var process = Process.Start(new ProcessStartInfo(msiexec, "/i \"" + path + "\"") { UseShellExecute = true, Verb = "runas" })
            ?? throw new InvalidOperationException(L.Text("WinFspInstallFailed"));
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
    }

    public static async Task<EngineUpdateInfo> CheckWinFspUpdateAsync(string installedVersion, CancellationToken ct)
    {
        using var json = await ReadWinFspReleaseAsync(ct).ConfigureAwait(false);
        var root = json.RootElement;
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

    public static bool IsDevelopmentCopy =>
        AppPaths.ForeignData || Debugger.IsAttached || AutostartEntry.IsSourceBuild(AppContext.BaseDirectory);

    public static string? ReadAutostart()
    {
        using RegistryKey? run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return run?.GetValue("rcloneWinLE") as string;
    }

    public static void SetAutostart(bool enabled)
    {
        // A development copy must not redirect the installed app's autostart.
        if (IsDevelopmentCopy) return;
        using RegistryKey run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (enabled)
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException(L.Text("ApplicationPathIsMissing"));
            run.SetValue("rcloneWinLE", AutostartEntry.Command(executable));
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
