// SPDX-License-Identifier: Apache-2.0
// Adapted from Rclone UI 3.7.7 lib/rclone/mount.ts and lib/rclone/api.ts.
// Changed 2026-11-18: WPF/CLI lifecycle, isolated Windows consoles, bounded retries,
// explicit drive letters, no Remote Control HTTP daemon, no forced mount termination.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RcloneWinLE.Core;

namespace RcloneWinLE.Services;

public enum MountState { Disconnected, Connecting, Connected, Reconnecting, Disconnecting, Error }

public sealed record MountStatus(Guid MappingId, MountState State, string Message,
    int? ProcessId = null, int? ExitCode = null);

/// <summary>
/// Keeps desired connection state separately from the actual process state.
/// No status here certifies that an upload has reached OneDrive.
/// </summary>
public sealed class MountService : IAsyncDisposable
{
    private static readonly TimeSpan[] ReconnectDelays =
    [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)];
    private readonly IRcloneRunner _runner;
    private readonly Func<string> _enginePath;
    private readonly string _configPath;
    private readonly Func<IReadOnlyDictionary<string, string>> _configEnvironment;
    private readonly string _logDirectory;
    private readonly Func<bool> _engineChanging;
    private readonly ConcurrentDictionary<Guid, MountRuntime> _mounts = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _monitor;
    private bool _disposed;

    public MountService(IRcloneRunner runner, Func<string> enginePath, string configPath,
        Func<IReadOnlyDictionary<string, string>> configEnvironment, string logDirectory,
        Func<bool>? engineChanging = null)
    {
        _runner = runner;
        _enginePath = enginePath;
        _configPath = configPath;
        _configEnvironment = configEnvironment;
        _logDirectory = logDirectory;
        _engineChanging = engineChanging ?? (() => false);
        _monitor = MonitorAsync(_lifetime.Token);
    }

    public event EventHandler<MountStatus>? StatusChanged;

    // Includes in-flight starts and requested reconnects. Engine/config changes must
    // not race a new mount merely because its OS process has not been created yet.
    public bool HasRunningMounts => _mounts.Values.Any(x => x.Host is not null || x.Desired);

    public MountStatus GetStatus(Guid id) => _mounts.TryGetValue(id, out var runtime)
        ? runtime.Status
        : new MountStatus(id, MountState.Disconnected, "Getrennt");

    public string GetDisconnectWarning(Guid id)
    {
        if (!_mounts.TryGetValue(id, out var runtime) || runtime.Mapping.ReadOnly)
            return "Offene Dateien vor dem Trennen schließen.";
        return runtime.Mapping.CacheMode == VfsCacheMode.Off
            ? "Offene Dateien schließen und Dateiübertragungen beenden. Ohne Dateicache können unterbrochene Schreibvorgänge nicht wiederaufgenommen werden. Der Upload-Abschluss kann nicht automatisch bestätigt werden. Jetzt trennen?"
            : "Offene Dateien schließen und Uploads abwarten. Der Upload-Abschluss kann nicht automatisch bestätigt werden. Der Cache bleibt erhalten; ausstehende Daten benötigen erneut dasselbe Mapping und denselben Cache. Jetzt trennen?";
    }

    public async Task ConnectAsync(DriveMapping mapping, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_engineChanging()) throw new InvalidOperationException("Die Rclone-Engine wird gerade gewechselt. Bitte danach verbinden.");
            var errors = MappingValidation.Validate(mapping,
                _mounts.Values.Where(x => x.Desired || x.Host is not null).Select(x => x.Mapping));
            if (errors.Count != 0) throw new ArgumentException(string.Join(Environment.NewLine, errors));

            if (_mounts.TryGetValue(mapping.Id, out var previous) && previous.Host is not null)
            {
                if (!previous.Host.HasExited)
                {
                    if (previous.Status.State == MountState.Connected && SameMountConfiguration(previous.Mapping, mapping))
                        return; // "Connect all" is safe and idempotent for unchanged live mappings.
                    throw new InvalidOperationException("Dieses Mapping ist bereits aktiv. Vor Änderungen zuerst trennen.");
                }
                previous.Host.Dispose();
                previous.Host = null;
            }
            var runtime = new MountRuntime(mapping.Copy()) { Desired = true };
            _mounts[mapping.Id] = runtime;
            try
            {
                await StartCoreAsync(runtime, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                runtime.Desired = false;
                await CancelStartAsync(runtime).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or
                                            JsonException or Win32Exception or TimeoutException)
            {
                ScheduleReconnect(runtime, ex.Message);
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task DisconnectAsync(Guid id, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_mounts.TryGetValue(id, out var runtime))
                await StopCoreAsync(runtime, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task DisconnectAllAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Suppress every pending retry before waiting for the first process.
            foreach (var runtime in _mounts.Values) runtime.Desired = false;
            List<Exception> failures = [];
            foreach (var runtime in _mounts.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { await StopCoreAsync(runtime, cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or TimeoutException)
                { failures.Add(ex); }
            }
            if (failures.Count != 0)
                throw new InvalidOperationException("Nicht alle Laufwerke konnten getrennt werden. Die noch aktiven Prozesse bleiben erhalten. " +
                    string.Join(" ", failures.Select(x => x.Message)));
        }
        finally { _gate.Release(); }
    }

    private async Task StartCoreAsync(MountRuntime runtime, CancellationToken cancellationToken)
    {
        if (_engineChanging()) throw new InvalidOperationException("Ein Engine-Wechsel ist aktiv.");
        if (runtime.Host is not null && !runtime.Host.HasExited)
            throw new InvalidOperationException("Der bisherige Rclone-Prozess ist noch aktiv.");
        runtime.Host?.Dispose();
        runtime.Host = null;
        if (IsDrivePresent(runtime.Mapping.DriveLetter))
        {
            runtime.Desired = false; // Never wait to take over a drive owned by another application.
            throw new InvalidOperationException($"Laufwerk {runtime.Mapping.MountPoint} ist bereits belegt.");
        }
        var engine = _enginePath();
        if (string.IsNullOrWhiteSpace(engine) || !File.Exists(engine))
        {
            runtime.Desired = false;
            throw new FileNotFoundException("Bitte zuerst eine Rclone-Engine einrichten.");
        }
        if (!File.Exists(_configPath))
        {
            runtime.Desired = false;
            throw new FileNotFoundException("Bitte zuerst OneDrive einrichten oder eine rclone.conf importieren.");
        }
        SetStatus(runtime, MountState.Connecting, "Cloud-Ordner wird geprüft …");
        var environment = _configEnvironment();
        var probe = await _runner.RunAsync(engine,
            ["lsjson", runtime.Mapping.RemoteSource, "--stat", "--no-modtime", "--no-mimetype",
                "--config", _configPath, "--ask-password=false", "--contimeout", "15s",
                "--timeout", "30s", "--retries", "1", "--low-level-retries", "1"],
            environment, timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (probe.ExitCode != 0)
            throw new InvalidOperationException($"Der Cloud-Ordner konnte nicht geprüft werden (Rclone {probe.ExitCode}). Anmeldung, Zielpfad und Netzwerk prüfen.");
        using (var item = JsonDocument.Parse(probe.Output))
        {
            if (item.RootElement.ValueKind != JsonValueKind.Object ||
                !item.RootElement.TryGetProperty("IsDir", out var directory) || directory.ValueKind != JsonValueKind.True)
            {
                runtime.Desired = false;
                throw new InvalidOperationException("Das gewählte Cloud-Ziel ist kein vorhandener Ordner.");
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (_engineChanging()) throw new InvalidOperationException("Ein Engine-Wechsel ist aktiv.");
        if (IsDrivePresent(runtime.Mapping.DriveLetter))
        {
            runtime.Desired = false;
            throw new InvalidOperationException($"Laufwerk {runtime.Mapping.MountPoint} wurde inzwischen anderweitig belegt.");
        }
        Directory.CreateDirectory(_logDirectory);
        if (runtime.Mapping.CacheMode != VfsCacheMode.Off)
            Directory.CreateDirectory(runtime.Mapping.EffectiveCacheDirectory);
        runtime.StartedAt = DateTimeOffset.UtcNow;
        runtime.Host = WindowsMountHost.Start(engine,
            MountArguments.Build(runtime.Mapping, _configPath, Path.Combine(_logDirectory, runtime.Mapping.Id.ToString("N") + ".log")),
            environment);
        SetStatus(runtime, MountState.Connecting, "Laufwerk wird eingebunden …");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (runtime.Host.HasExited)
            {
                int? exit = runtime.Host.ExitCode;
                runtime.Host.Dispose();
                runtime.Host = null;
                runtime.LastExitCode = exit;
                throw new InvalidOperationException($"Rclone hat den Mount beendet (Code {exit}). WinFsp und das Mapping-Protokoll prüfen.");
            }
            if (IsExpectedMountPresent(runtime.Mapping))
            {
                runtime.ConnectedAt = DateTimeOffset.UtcNow;
                SetStatus(runtime, MountState.Connected, "Laufwerk eingebunden");
                return;
            }
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        // SEMANTIC ANCHOR: late-mount-detection. Do not report a living mount process
        // as failed merely because WinFsp/Explorer is late. The monitor keeps checking
        // the same owned process without starting another one or interrupting uploads.
        SetStatus(runtime, MountState.Connecting, "Rclone läuft; Laufwerksbuchstabe wird weiter geprüft …");
    }

    private async Task StopCoreAsync(MountRuntime runtime, CancellationToken cancellationToken)
    {
        runtime.Desired = false;
        if (runtime.Host is null)
        {
            SetStatus(runtime, MountState.Disconnected, "Getrennt");
            return;
        }
        SetStatus(runtime, MountState.Disconnecting, "Laufwerk wird getrennt …");
        try
        {
            if (!await runtime.Host.StopGracefullyAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false))
                throw new TimeoutException($"Rclone für {runtime.Mapping.MountPoint} reagiert noch nicht auf das Trennsignal. Es wird nicht erzwungen beendet.");
            runtime.LastExitCode = runtime.Host.ExitCode;
            runtime.Host.Dispose();
            runtime.Host = null;
            SetStatus(runtime, MountState.Disconnected, DisconnectedMessage(runtime.Mapping));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or
                                        TimeoutException or OperationCanceledException)
        {
            SetStatus(runtime, MountState.Error, ex is OperationCanceledException
                ? "Trennen abgebrochen; Prozessstatus wird weiter überwacht."
                : ex.Message);
            throw;
        }
    }

    private async Task CancelStartAsync(MountRuntime runtime)
    {
        if (runtime.Host is null)
        {
            SetStatus(runtime, MountState.Disconnected, "Verbinden abgebrochen");
            return;
        }
        try { await StopCoreAsync(runtime, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or TimeoutException)
        { SetStatus(runtime, MountState.Error, "Verbinden abgebrochen. Der gestartete Prozess bleibt überwacht: " + ex.Message); }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    foreach (var runtime in _mounts.Values)
                    {
                        try
                        {
                            if (runtime.Host is not null)
                            {
                                if (runtime.Host.HasExited)
                                {
                                    runtime.LastExitCode = runtime.Host.ExitCode;
                                    runtime.Host.Dispose();
                                    runtime.Host = null;
                                    if (runtime.Desired)
                                        ScheduleReconnect(runtime, $"Rclone wurde beendet (Code {runtime.LastExitCode}).");
                                    else
                                        SetStatus(runtime, MountState.Disconnected, DisconnectedMessage(runtime.Mapping));
                                }
                                else
                                {
                                    // A live mount is never restarted on network loss or wakeup.
                                    // Rclone owns HTTP retry and VFS write-back for that process.
                                    bool visible = IsExpectedMountPresent(runtime.Mapping);
                                    if (visible)
                                    {
                                        if (runtime.Status.State != MountState.Connected)
                                        {
                                            runtime.ConnectedAt = DateTimeOffset.UtcNow;
                                            SetStatus(runtime, MountState.Connected, "Laufwerk eingebunden");
                                        }
                                        else if (DateTimeOffset.UtcNow - runtime.ConnectedAt > TimeSpan.FromMinutes(2))
                                            runtime.RetryCount = 0;
                                    }
                                    else if (runtime.Status.State == MountState.Connected)
                                        SetStatus(runtime, MountState.Error, "Rclone läuft, aber das zugehörige Laufwerk ist nicht mehr sichtbar. Bitte kontrolliert trennen.");
                                    else if (runtime.Status.State == MountState.Connecting &&
                                             DateTimeOffset.UtcNow - runtime.StartedAt > TimeSpan.FromSeconds(90))
                                        SetStatus(runtime, MountState.Error, "Rclone läuft, aber das Laufwerk ist weiterhin nicht erreichbar. Mount-Protokoll prüfen oder kontrolliert trennen; Erkennung läuft weiter.");
                                    continue;
                                }
                            }
                            if (!runtime.Desired || !runtime.Mapping.AutoReconnect || _engineChanging() ||
                                DateTimeOffset.UtcNow < runtime.NextRetry) continue;
                            runtime.RetryCount++;
                            await StartCoreAsync(runtime, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or
                                                        JsonException or Win32Exception or TimeoutException)
                        { ScheduleReconnect(runtime, ex.Message); }
                    }
                }
                finally { _gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void ScheduleReconnect(MountRuntime runtime, string reason)
    {
        if (runtime.Host is not null)
        {
            // An unresolved start/stop is still a live owned process, not a retry candidate.
            runtime.Desired = false;
            SetStatus(runtime, MountState.Error, reason);
            return;
        }
        if (runtime.Desired && runtime.Mapping.AutoReconnect && runtime.RetryCount < ReconnectDelays.Length)
        {
            var delay = ReconnectDelays[runtime.RetryCount];
            runtime.NextRetry = DateTimeOffset.UtcNow + delay;
            SetStatus(runtime, MountState.Reconnecting,
                $"{reason} Neuer Versuch in {delay.TotalSeconds:0} s ({runtime.RetryCount + 1}/{ReconnectDelays.Length}).");
        }
        else
        {
            runtime.Desired = false;
            SetStatus(runtime, MountState.Error, runtime.RetryCount >= ReconnectDelays.Length
                ? reason + " Automatische Versuche ausgeschöpft; bitte manuell verbinden."
                : reason);
        }
    }

    private void SetStatus(MountRuntime runtime, MountState state, string message)
    {
        var next = new MountStatus(runtime.Mapping.Id, state, message,
            runtime.Host?.ProcessId, runtime.LastExitCode);
        if (next == runtime.Status) return;
        runtime.Status = next;
        StatusChanged?.Invoke(this, runtime.Status);
    }

    private static bool IsDrivePresent(string letter)
    {
        uint drives = GetLogicalDrives();
        if (drives == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows-Laufwerke konnten nicht ermittelt werden.");
        int bit = char.ToUpperInvariant(letter[0]) - 'A';
        return bit is >= 0 and < 26 && (drives & (1u << bit)) != 0;
    }

    private static bool SameMountConfiguration(DriveMapping left, DriveMapping right) =>
        left.Id == right.Id && left.Name == right.Name &&
        left.DriveLetter.Equals(right.DriveLetter, StringComparison.OrdinalIgnoreCase) &&
        left.RemoteSource == right.RemoteSource && left.NetworkMode == right.NetworkMode && left.CacheMode == right.CacheMode &&
        left.CacheDirectory.Equals(right.CacheDirectory, StringComparison.OrdinalIgnoreCase) &&
        left.CacheMaxSizeGiB == right.CacheMaxSizeGiB && left.CacheMaxAgeHours == right.CacheMaxAgeHours &&
        left.ReadOnly == right.ReadOnly && left.AutoReconnect == right.AutoReconnect;

    private static string DisconnectedMessage(DriveMapping mapping) =>
        mapping.CacheMode == VfsCacheMode.Off ? "Getrennt" : "Getrennt; Cache erhalten";

    private static bool IsExpectedMountPresent(DriveMapping mapping)
    {
        if (!IsDrivePresent(mapping.DriveLetter)) return false;
        if (!mapping.NetworkMode)
            return HasExpectedVolumeLabel(mapping);
        var length = 512;
        var remote = new StringBuilder(length);
        var result = WNetGetConnection(mapping.MountPoint, remote, ref length);
        if (result == 234 && length < 32768) // ERROR_MORE_DATA; cap allocations.
        {
            remote = new StringBuilder(length);
            result = WNetGetConnection(mapping.MountPoint, remote, ref length);
        }
        // Some Windows/WinFsp combinations expose the drive before WNetGetConnection
        // reports the UNC path. The label is a second identity check for our live process.
        return (result == 0 && string.Equals(remote.ToString(), MountArguments.NetworkShareName(mapping), StringComparison.OrdinalIgnoreCase))
            || HasExpectedVolumeLabel(mapping);
    }

    private static bool HasExpectedVolumeLabel(DriveMapping mapping)
    {
        var label = new StringBuilder(256);
        if (!GetVolumeInformation(mapping.MountPoint + "\\", label, label.Capacity,
                out _, out _, out _, null, 0))
            return false;
        string expected = mapping.NetworkMode
            ? MountArguments.NetworkShareName(mapping).Split('\\').Last()
            : MountArguments.VolumeLabel(mapping);
        return string.Equals(label.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        // If a mount refuses to stop, propagate to the caller so it can keep the
        // application open. Never dispose ownership or silently terminate the mount.
        await DisconnectAllAsync().ConfigureAwait(false);
        _disposed = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _monitor.ConfigureAwait(false);
        _lifetime.Dispose();
        _gate.Dispose();
    }

    private sealed class MountRuntime(DriveMapping mapping)
    {
        public DriveMapping Mapping { get; } = mapping;
        public WindowsMountHost? Host;
        public bool Desired;
        public int RetryCount;
        public DateTimeOffset NextRetry;
        public DateTimeOffset ConnectedAt;
        public DateTimeOffset StartedAt;
        public int? LastExitCode;
        public MountStatus Status = new(mapping.Id, MountState.Disconnected, "Getrennt");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetLogicalDrives();

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string rootPathName, StringBuilder volumeNameBuffer,
        int volumeNameSize, out uint volumeSerialNumber, out uint maximumComponentLength,
        out uint fileSystemFlags, StringBuilder? fileSystemNameBuffer, int fileSystemNameSize);

    [DllImport("mpr.dll", EntryPoint = "WNetGetConnectionW", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
}
