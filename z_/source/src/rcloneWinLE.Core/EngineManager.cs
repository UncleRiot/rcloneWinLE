// Adapted for rcloneWinLE from Rclone UI 3.7.7 (Apache-2.0):
// lib/rclone/versions.ts, lib/rclone/common.ts and src-tauri/src/zookeeper.rs.
// Changed: native C# process probes, no RC server, staged updates, atomic manifest and rollback.
// The original license and attribution are included in licenses/ and NOTICE.txt.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

public sealed record EngineInfo(
    string Path,
    string Version,
    string VersionDetails,
    string Sha256,
    bool SupportsSelfUpdate);

public sealed record EngineUpdateInfo(string? CurrentVersion, string LatestVersion, bool UpdateAvailable);

public sealed record EngineProgress(string Message, long DownloadedBytes = 0, long? TotalBytes = null);

/// <summary>
/// Owns the one authoritative engine selection. Configuration, cache and application settings
/// deliberately live elsewhere. No method changes a system rclone installation.
/// </summary>
public sealed class EngineManager
{
    private const long MaxDownloadBytes = 256L * 1024 * 1024;
    private const long MaxTextBytes = 2L * 1024 * 1024;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);
    private static readonly HttpClient DownloadClient = CreateDownloadClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _root;
    private readonly string _manifestPath;
    private readonly IRcloneRunner _runner;
    private readonly Func<bool> _isBusy;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private EngineManifest _manifest = new();
    private int _changing;

    public EngineManager(string rootDirectory, IRcloneRunner runner, Func<bool> isBusy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(isBusy);
        _root = System.IO.Path.GetFullPath(rootDirectory);
        _manifestPath = System.IO.Path.Combine(_root, "engine.json");
        _runner = runner;
        _isBusy = isBusy;
    }

    public string? ActivePath => ResolveManagedPath(_manifest.ActiveRelativePath);
    public string? PreviousPath => ResolveManagedPath(_manifest.PreviousRelativePath);
    public bool HasEngine => ActivePath is { } path && File.Exists(path);
    public bool CanRollback => PreviousPath is { } path && File.Exists(path);

    // ENGINE_LIFECYCLE: The application also checks this before mount start / reconnect.
    // Together with its serialized commands and _isBusy, no active engine is switched live.
    public bool IsChangingEngine => Volatile.Read(ref _changing) != 0;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            if (!File.Exists(_manifestPath)) return;
            await using var stream = File.OpenRead(_manifestPath);
            var loaded = await JsonSerializer.DeserializeAsync<EngineManifest>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false) ?? throw new InvalidDataException("Die Engine-Auswahl ist leer oder beschädigt.");
            if (loaded.SchemaVersion != 1)
                throw new InvalidDataException("Die Engine-Auswahl stammt aus einer nicht unterstützten App-Version.");
            _ = ResolveManagedPath(loaded.ActiveRelativePath);
            _ = ResolveManagedPath(loaded.PreviousRelativePath);
            _manifest = loaded;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Reads the actual active binary. A persisted label is never used as its version.</summary>
    public Task<EngineInfo> GetActiveInfoAsync(CancellationToken cancellationToken = default)
    {
        var path = ActivePath ?? throw new InvalidOperationException("Noch keine Rclone-Engine eingerichtet.");
        return ProbeAsync(path, cancellationToken);
    }

    /// <summary>
    /// Copies a user-selected executable first, then probes that exact copy and activates it.
    /// An optional SHA-256 must match before the executable is started.
    /// </summary>
    public async Task<EngineInfo> ImportAsync(string executablePath, string? expectedSha256 = null,
        IProgress<EngineProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!string.Equals(System.IO.Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Bitte eine Windows-Datei rclone.exe auswählen.");
        if (expectedSha256 is not null && !IsSha256(expectedSha256.Trim()))
            throw new ArgumentException("Der SHA-256-Prüfwert muss genau 64 Hexadezimalzeichen enthalten.", nameof(expectedSha256));

        return await ChangeAsync(async staging =>
        {
            var candidate = System.IO.Path.Combine(staging, "rclone.exe");
            var input = new FileInfo(executablePath);
            if (!input.Exists || input.Length is <= 0 or > MaxDownloadBytes)
                throw new InvalidDataException("Die ausgewählte Engine-Datei fehlt oder ist ungewöhnlich groß.");
            progress?.Report(new("Engine wird in den eigenen Versionsordner kopiert …"));
            await CopyBoundedAsync(executablePath, candidate, MaxDownloadBytes, cancellationToken).ConfigureAwait(false);
            var actual = await ComputeSha256Async(candidate, cancellationToken).ConfigureAwait(false);
            if (expectedSha256 is not null && !actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Der SHA-256-Prüfwert der Engine stimmt nicht überein. Sie wurde nicht gestartet.");
            progress?.Report(new("Version und benötigte Befehle werden geprüft …"));
            var info = await ProbeAsync(candidate, cancellationToken).ConfigureAwait(false);
            return await PublishAndActivateAsync(staging, info, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<EngineUpdateInfo> CheckUpdateAsync(CancellationToken cancellationToken = default)
    {
        var latest = await ReadLatestStableVersionAsync(cancellationToken).ConfigureAwait(false);
        string? current = null;
        if (HasEngine)
            current = (await GetActiveInfoAsync(cancellationToken).ConfigureAwait(false)).Version;
        var currentStable = current is null ? null : TryParseStableVersion(current);
        var latestStable = TryParseStableVersion(latest) ?? throw new InvalidDataException("Ungültige stabile Rclone-Version.");
        // Development builds are reported as a different version, never silently ranked as stable.
        var available = currentStable is null || latestStable.CompareTo(currentStable) > 0;
        return new(current, latest, available);
    }

    /// <summary>
    /// Uses the already trusted rclone selfupdate implementation for hash/signature verification.
    /// The output goes to staging; the running executable is never overwritten.
    /// </summary>
    public async Task<EngineInfo> UpdateAsync(string? exactStableVersion = null,
        IProgress<EngineProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (exactStableVersion is not null) exactStableVersion = NormalizeStableVersion(exactStableVersion);
        return await ChangeAsync(async staging =>
        {
            var current = await GetActiveInfoAsync(cancellationToken).ConfigureAwait(false);
            if (!current.SupportsSelfUpdate)
                throw new InvalidOperationException("Diese Engine unterstützt kein geprüftes selfupdate --output. Bitte eine offizielle Engine-Datei importieren.");
            var candidate = System.IO.Path.Combine(staging, "rclone.exe");
            List<string> arguments = ["selfupdate", "--stable", "--output", candidate];
            if (exactStableVersion is not null) arguments.AddRange(["--version", exactStableVersion]);
            progress?.Report(new("Rclone lädt und prüft die neue Engine …"));
            var result = await _runner.RunAsync(current.Path, arguments, timeout: TimeSpan.FromMinutes(10),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            EnsureSuccess(result, "Engine-Update");
            progress?.Report(new("Neue Engine wird auf benötigte Funktionen geprüft …"));
            var info = await ProbeAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (exactStableVersion is not null && info.Version != exactStableVersion)
                throw new InvalidDataException("Die geladene Engine meldet nicht die angeforderte Version.");
            return await PublishAndActivateAsync(staging, info, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Bootstraps from the official HTTPS distribution and its SHA256SUMS file. This performs a
    /// SHA-256 integrity check, not an independent PGP signature check. Later UpdateAsync delegates
    /// signature verification to rclone itself.
    /// </summary>
    public async Task<EngineInfo> DownloadInitialAsync(string? stableVersion = null,
        IProgress<EngineProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (stableVersion is not null) stableVersion = NormalizeStableVersion(stableVersion);
        return await ChangeAsync(async staging =>
        {
            if (HasEngine)
                throw new InvalidOperationException("Eine Engine ist bereits eingerichtet. Bitte Engine aktualisieren verwenden.");
            var version = stableVersion ?? await ReadLatestStableVersionAsync(cancellationToken).ConfigureAwait(false);
            var architecture = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "amd64",
                Architecture.X86 => "386",
                Architecture.Arm64 => "arm64",
                _ => throw new PlatformNotSupportedException("Diese Windows-Prozessorarchitektur wird nicht unterstützt.")
            };
            var baseName = $"rclone-v{version}-windows-{architecture}";
            var archiveName = baseName + ".zip";
            var baseUri = $"https://downloads.rclone.org/v{version}/";
            progress?.Report(new($"Offizielle Rclone-Engine {version} wird geladen …"));
            var sums = await ReadTextAsync(new Uri(baseUri + "SHA256SUMS"), MaxTextBytes, cancellationToken).ConfigureAwait(false);
            var expected = ParseExpectedSha256(sums, archiveName)
                ?? throw new InvalidDataException("Der offizielle Prüfsummenindex enthält keinen eindeutigen passenden SHA-256-Wert.");
            var archivePath = System.IO.Path.Combine(staging, "download.zip");
            await DownloadFileAsync(new Uri(baseUri + archiveName), archivePath, progress, cancellationToken).ConfigureAwait(false);
            var actual = await ComputeSha256Async(archivePath, cancellationToken).ConfigureAwait(false);
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Der SHA-256-Prüfwert des Downloads stimmt nicht überein.");

            progress?.Report(new("Prüfsumme bestätigt; Engine wird entpackt und geprüft …"));
            await ExtractExecutableAsync(archivePath, baseName, staging, cancellationToken).ConfigureAwait(false);
            File.Delete(archivePath);
            var info = await ProbeAsync(System.IO.Path.Combine(staging, "rclone.exe"), cancellationToken).ConfigureAwait(false);
            if (info.Version != version)
                throw new InvalidDataException("Die heruntergeladene Engine meldet eine unerwartete Version.");
            return await PublishAndActivateAsync(staging, info, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<EngineInfo> RollbackAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref _changing, 1);
        try
        {
            EnsureIdle();
            var previous = PreviousPath ?? throw new InvalidOperationException("Keine vorherige Engine-Version vorhanden.");
            var info = await ProbeAsync(previous, cancellationToken).ConfigureAwait(false);
            EnsureIdle();
            var next = new EngineManifest
            {
                ActiveRelativePath = _manifest.PreviousRelativePath,
                PreviousRelativePath = _manifest.ActiveRelativePath
            };
            await SaveManifestAsync(next, cancellationToken).ConfigureAwait(false);
            return info;
        }
        finally
        {
            Interlocked.Exchange(ref _changing, 0);
            _gate.Release();
        }
    }

    public async Task<EngineInfo> ProbeAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        executablePath = System.IO.Path.GetFullPath(executablePath);
        ValidatePortableExecutable(executablePath);
        var versionResult = await _runner.RunAsync(executablePath, ["version"], timeout: ProbeTimeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        EnsureSuccess(versionResult, "Engine-Version prüfen");
        var version = ParseVersionOutput(versionResult.Output)
            ?? throw new InvalidDataException("Die Datei meldet keine erkennbare Rclone-Version.");
        // ENGINE_COMPATIBILITY: Probe the commands actually used by this application. This is
        // a capability check; it does not claim that every future release is regression-tested.
        await ProbeHelpAsync(executablePath, ["mount", "--help"],
            ["--vfs-cache-mode", "--vfs-cache-max-size", "--vfs-cache-max-age", "--vfs-write-back", "--volname", "--network-mode"], cancellationToken)
            .ConfigureAwait(false);
        // Global flags are not reliably included by `mount --help`. Probe their own documented
        // command so older engines lacking log rotation cannot be activated and then fail to mount.
        await ProbeHelpAsync(executablePath, ["help", "flags"],
            ["--log-file-max-size", "--log-file-max-backups", "--log-file-max-age", "--use-json-log", "--password-command"], cancellationToken)
            .ConfigureAwait(false);
        await ProbeHelpAsync(executablePath, ["config", "create", "--help"],
            ["--non-interactive", "--continue", "--state", "--result", "--all", "--obscure"], cancellationToken).ConfigureAwait(false);
        await ProbeHelpAsync(executablePath, ["config", "encryption", "set", "--help"], [], cancellationToken)
            .ConfigureAwait(false);
        await ProbeHelpAsync(executablePath, ["lsjson", "--help"], ["--dirs-only", "--stat", "--no-modtime", "--no-mimetype"], cancellationToken)
            .ConfigureAwait(false);
        var selfUpdate = await _runner.RunAsync(executablePath, ["selfupdate", "--help"], timeout: ProbeTimeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var supportsSelfUpdate = selfUpdate.ExitCode == 0 &&
            (selfUpdate.Output + selfUpdate.Error).Contains("--output", StringComparison.Ordinal);
        var hash = await ComputeSha256Async(executablePath, cancellationToken).ConfigureAwait(false);
        return new(executablePath, version, versionResult.Output.Trim(), hash, supportsSelfUpdate);
    }

    public static string? ParseVersionOutput(string output)
    {
        var firstLine = output.Split('\n', 2)[0].Trim().TrimStart('\uFEFF');
        var match = Regex.Match(firstLine, @"^rclone v(?<version>[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:[-+][A-Za-z0-9.+-]+)?)$",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Groups["version"].Value : null;
    }

    public static string? ParseExpectedSha256(string text, string archiveName)
    {
        string? expected = null;
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !IsSha256(parts[0]) || parts[1].TrimStart('*') != archiveName) continue;
            // Reject duplicate entries, including duplicates with the same hash.
            if (expected is not null) return null;
            expected = parts[0].ToLowerInvariant();
        }
        return expected;
    }

    private async Task<EngineInfo> ChangeAsync(Func<string, Task<EngineInfo>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref _changing, 1);
        string? staging = null;
        try
        {
            EnsureIdle();
            Directory.CreateDirectory(_root);
            staging = System.IO.Path.Combine(_root, ".staging-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            return await action(staging).ConfigureAwait(false);
        }
        finally
        {
            // Staging never contains cache or configuration. Failed cleanup is harmless and does
            // not replace the meaningful validation/update exception with a cleanup exception.
            if (staging is not null && Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Interlocked.Exchange(ref _changing, 0);
            _gate.Release();
        }
    }

    private async Task<EngineInfo> PublishAndActivateAsync(string staging, EngineInfo info, CancellationToken cancellationToken)
    {
        EnsureIdle();
        var folderName = $"v{info.Version}-{info.Sha256[..16]}";
        var destination = System.IO.Path.Combine(_root, folderName);
        var installedPath = System.IO.Path.Combine(destination, "rclone.exe");
        if (Directory.Exists(destination))
        {
            if (!File.Exists(installedPath) ||
                !string.Equals(await ComputeSha256Async(installedPath, cancellationToken).ConfigureAwait(false), info.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException("Im Zielordner liegt bereits eine abweichende Engine. Die aktive Auswahl bleibt unverändert.");
        }
        else
        {
            Directory.Move(staging, destination);
        }
        cancellationToken.ThrowIfCancellationRequested();
        EnsureIdle();
        var relative = System.IO.Path.Combine(folderName, "rclone.exe");
        if (!string.Equals(relative, _manifest.ActiveRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            var next = new EngineManifest { ActiveRelativePath = relative, PreviousRelativePath = _manifest.ActiveRelativePath };
            await SaveManifestAsync(next, cancellationToken).ConfigureAwait(false);
        }
        return info with { Path = installedPath };
    }

    private async Task SaveManifestAsync(EngineManifest next, CancellationToken cancellationToken)
    {
        var temporary = _manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, JsonOptions);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _manifestPath, overwrite: true);
            _manifest = next;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private string? ResolveManagedPath(string? relative)
    {
        if (relative is null) return null;
        if (string.IsNullOrWhiteSpace(relative) || System.IO.Path.IsPathRooted(relative))
            throw new InvalidDataException("Ungültiger Engine-Pfad in der gespeicherten Auswahl.");
        var fullPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(_root, relative));
        var prefix = _root.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(System.IO.Path.GetFileName(fullPath), "rclone.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Die Engine-Auswahl verweist außerhalb des eigenen Versionsordners.");
        return fullPath;
    }

    private void EnsureIdle()
    {
        if (_isBusy())
            throw new InvalidOperationException("Vor einem Engine-Wechsel müssen alle Laufwerke getrennt und laufende Konfigurationsvorgänge beendet sein.");
    }

    private async Task ProbeHelpAsync(string executable, IReadOnlyList<string> arguments,
        IEnumerable<string> requiredFlags, CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(executable, arguments, timeout: ProbeTimeout, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        EnsureSuccess(result, "Engine-Funktionen prüfen");
        var help = result.Output + result.Error;
        foreach (var flag in requiredFlags)
            if (!help.Contains(flag, StringComparison.Ordinal))
                throw new InvalidDataException($"Diese Rclone-Engine unterstützt die benötigte Option {flag} nicht.");
    }

    private static void EnsureSuccess(CommandResult result, string operation)
    {
        if (result.ExitCode == 0) return;
        var detail = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
        detail = detail.Trim();
        if (detail.Length > 1600) detail = detail[..1600] + "…";
        throw new InvalidOperationException($"{operation} fehlgeschlagen (Exit {result.ExitCode}). {detail}");
    }

    private static bool IsSha256(string text) => text.Length == 64 && text.All(Uri.IsHexDigit);

    private static Version? TryParseStableVersion(string value) =>
        Regex.IsMatch(value, @"^[0-9]+\.[0-9]+\.[0-9]+$", RegexOptions.CultureInvariant) && Version.TryParse(value, out var result)
            ? result : null;

    private static string NormalizeStableVersion(string version)
    {
        version = version.Trim();
        if (version.StartsWith('v')) version = version[1..];
        if (TryParseStableVersion(version) is null)
            throw new ArgumentException("Bitte eine vollständige stabile Rclone-Version im Format 1.2.3 angeben.", nameof(version));
        return version;
    }

    private static async Task<string> ReadLatestStableVersionAsync(CancellationToken cancellationToken)
    {
        var text = await ReadTextAsync(new Uri("https://downloads.rclone.org/version.txt"), 512, cancellationToken).ConfigureAwait(false);
        var version = ParseVersionOutput(text) ?? throw new InvalidDataException("Die offizielle Versionsauskunft hat ein unbekanntes Format.");
        return NormalizeStableVersion(version);
    }

    private static HttpClient CreateDownloadClient()
    {
        // Reject redirects instead of silently broadening the trusted distribution host.
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("rcloneWinLE/engine-manager");
        return client;
    }

    private static async Task<string> ReadTextAsync(Uri uri, long maximum, CancellationToken cancellationToken)
    {
        using var response = await DownloadClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maximum) throw new InvalidDataException("Die Download-Antwort ist ungewöhnlich groß.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        await CopyStreamBoundedAsync(stream, memory, maximum, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static async Task DownloadFileAsync(Uri uri, string path, IProgress<EngineProgress>? progress, CancellationToken cancellationToken)
    {
        using var response = await DownloadClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        if (total > MaxDownloadBytes) throw new InvalidDataException("Das Engine-Archiv ist ungewöhnlich groß.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
        var buffer = new byte[65536];
        long transferred = 0;
        long lastReported = 0;
        while (true)
        {
            var count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            transferred += count;
            if (transferred > MaxDownloadBytes) throw new InvalidDataException("Das Engine-Archiv überschreitet die erlaubte Größe.");
            await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            if (transferred - lastReported >= 1024 * 1024)
            {
                progress?.Report(new("Rclone-Engine wird heruntergeladen …", transferred, total));
                lastReported = transferred;
            }
        }
        if (total.HasValue && transferred != total.Value) throw new EndOfStreamException("Der Engine-Download ist unvollständig.");
        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(new("Engine-Download abgeschlossen; Prüfsumme wird geprüft …", transferred, total));
    }

    private static async Task ExtractExecutableAsync(string archivePath, string baseName, string directory, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > 128) throw new InvalidDataException("Das Engine-Archiv enthält unerwartet viele Dateien.");
        var matches = archive.Entries.Where(e => e.FullName == baseName + "/rclone.exe").ToList();
        if (matches.Count != 1) throw new InvalidDataException("Das Archiv enthält keine eindeutige Windows-Rclone-Engine.");
        var executable = matches[0];
        if (executable.Length is <= 0 or > MaxDownloadBytes || ((executable.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            throw new InvalidDataException("Ungültiger Engine-Eintrag im Archiv.");
        // ENGINE_EXTRACTION: Never use an archive-controlled filename as a destination.
        await using (var source = executable.Open())
        await using (var target = new FileStream(System.IO.Path.Combine(directory, "rclone.exe"), FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         65536, FileOptions.Asynchronous))
            await CopyStreamBoundedAsync(source, target, MaxDownloadBytes, cancellationToken).ConfigureAwait(false);
        foreach (var licenseName in new[] { "COPYING", "LICENSE", "LICENSE.txt" })
        {
            var entry = archive.GetEntry(baseName + "/" + licenseName);
            if (entry is null) continue;
            if (entry.Length > MaxTextBytes) throw new InvalidDataException("Ungültiger Lizenzeintrag im Engine-Archiv.");
            await using var source = entry.Open();
            await using var target = new FileStream(System.IO.Path.Combine(directory, licenseName), FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous);
            await CopyStreamBoundedAsync(source, target, MaxTextBytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task CopyBoundedAsync(string sourcePath, string targetPath, long maximum, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        await using var target = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
        await CopyStreamBoundedAsync(source, target, maximum, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyStreamBoundedAsync(Stream source, Stream target, long maximum, CancellationToken cancellationToken)
    {
        var buffer = new byte[65536];
        long copied = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            copied += read;
            if (copied > maximum) throw new InvalidDataException("Die Datei überschreitet die erlaubte Größe.");
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static void ValidatePortableExecutable(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 64 or > MaxDownloadBytes) throw new InvalidDataException("Keine gültige Windows-Engine-Datei.");
        Span<byte> header = stackalloc byte[64];
        stream.ReadExactly(header);
        if (header[0] != 'M' || header[1] != 'Z') throw new InvalidDataException("Die Datei ist kein Windows-Programm.");
        var offset = BinaryPrimitives.ReadInt32LittleEndian(header[60..]);
        if (offset < 64 || offset > stream.Length - 6) throw new InvalidDataException("Ungültiger Windows-Programmheader.");
        stream.Position = offset;
        Span<byte> pe = stackalloc byte[6];
        stream.ReadExactly(pe);
        if (pe[0] != 'P' || pe[1] != 'E' || pe[2] != 0 || pe[3] != 0) throw new InvalidDataException("Ungültiger PE-Programmheader.");
        var machine = BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]);
        var expected = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 0x8664,
            Architecture.X86 => 0x014c,
            Architecture.Arm64 => 0xaa64,
            _ => throw new PlatformNotSupportedException("Nicht unterstützte Prozessorarchitektur.")
        };
        if (machine != expected) throw new InvalidDataException("Die Rclone-Engine passt nicht zur Prozessorarchitektur dieser Anwendung.");
    }

    private sealed class EngineManifest
    {
        public EngineManifest() { }
        public int SchemaVersion { get; set; } = 1;
        public string? ActiveRelativePath { get; set; }
        public string? PreviousRelativePath { get; set; }
    }
}
