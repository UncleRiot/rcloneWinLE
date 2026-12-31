// SPDX-License-Identifier: Apache-2.0
// Adapted from Rclone UI 3.7.7 lib/rclone/mount.ts and lib/rclone/api.ts.
// Changed 2026-11-18: WPF/CLI lifecycle, isolated Windows consoles, bounded retries,
// explicit drive letters, authenticated per-mount loopback RC, no forced mount termination.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RcloneWinLE.Core;

namespace RcloneWinLE.Services;

public enum MountState { Disconnected, Connecting, Connected, Reconnecting, Disconnecting, Error }

public sealed record MountStatus(Guid MappingId, MountState State, string Message,
    int? ProcessId = null, int? ExitCode = null)
{
    internal MountMessage? Localization { get; init; }
    public DateTimeOffset? ProcessStartedAt { get; init; }
    public bool SignInExpired { get; init; }
    public string DisplayMessage => Localization?.ToString() ?? Message;
}

// ANCHOR MOUNT_STATUS_LOCALIZATION: retain keys and arguments for live presentation.
// External error text is preserved verbatim rather than reverse-matched against translations.
internal sealed record MountMessage(string Value, bool IsLocalized, object?[]? Arguments = null)
{
    public static MountMessage Key(string key, params object?[] args) => new(key, true, args);
    public static MountMessage Raw(string text) => new(text, false);
    public override string ToString() => IsLocalized ? L.Text(Value, Arguments ?? []) : Value;
}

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
        : new MountStatus(id, MountState.Disconnected, L.Text("Disconnected")) { Localization = MountMessage.Key("Disconnected") };

    public async Task<TrayTransferSnapshot?> ReadTransferSnapshotAsync(Guid id, DateTimeOffset start, CancellationToken ct = default)
    {
        if (!_mounts.TryGetValue(id, out var runtime) || runtime.Status.ProcessStartedAt != start ||
            runtime.Status.ProcessId is not int pid || runtime.Rc is not { } rc) return null;
        var result = await TrayTransferStatus.ReadLiveAsync(rc, pid, runtime.Mapping, _logDirectory, start, runtime.Status.State == MountState.Connected, ct).ConfigureAwait(false);
        return runtime.Status.ProcessStartedAt == start && runtime.Status.ProcessId == pid && ReferenceEquals(runtime.Rc, rc) ? result : null;
    }

    /// <summary>Size of a file at the remote itself; null if it is not there, negative if unknown.</summary>
    public async Task<long?> RemoteSizeAsync(Guid id, DateTimeOffset start, string source, string path, CancellationToken ct = default)
    {
        var (rc, pid) = CurrentControl(id, start);
        var result = await rc.CallAsync(pid, "operations/stat", new { fs = source, remote = path }, ct).ConfigureAwait(false);
        if (!result.TryGetProperty("item", out var item)) throw new IOException(L.Text("TrayUnavailable"));
        return item.ValueKind != JsonValueKind.Object ? null
            : item.TryGetProperty("Size", out var size) && size.TryGetInt64(out long bytes) ? bytes : -1;
    }

    // ANCHOR CHECK_RC: RC of the running mount, for the upload check.
    public async Task<JsonElement> CheckCallAsync(Guid id, DateTimeOffset start, string method, object parameters, CancellationToken ct)
    {
        var (rc, pid) = CurrentControl(id, start);
        return await rc.CallAsync(pid, method, parameters, ct).ConfigureAwait(false);
    }

    // ANCHOR CHECK_COMPARE: cryptcheck of one cache file against the remote; reads only, output is not surfaced.
    public async Task<string> CompareAsync(bool crypt, string localFolder, string remoteFolder, string name, CancellationToken ct)
    {
        string list = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(list, name + "\n", new UTF8Encoding(false), ct).ConfigureAwait(false);
            var environment = new Dictionary<string, string>(_configEnvironment(), StringComparer.OrdinalIgnoreCase)
            {
                ["RCLONE_CONFIG"] = _configPath
            };
            var result = await _runner.RunAsync(_enginePath(), [crypt ? "cryptcheck" : "check", localFolder, remoteFolder,
                "--files-from-raw", list, "--one-way", "--combined", "-", "--config", _configPath, "--ask-password=false",
                "--log-level", "NOTICE"], environment, timeout: TimeSpan.FromHours(1), cancellationToken: ct).ConfigureAwait(false);
            var lines = result.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            // rclone counts a file without a hash as equal and only says so in its summary.
            if (result.Error.Contains("could not be checked", StringComparison.Ordinal)) return "error";
            return lines.Contains("* " + name) ? "differs" : result.ExitCode == 0 && lines.Contains("= " + name) ? "match" : "error";
        }
        catch (TimeoutException) { return "error"; }
        finally
        {
            try { File.Delete(list); }
            catch (IOException) { }
        }
    }

    public async Task SetUploadExpiryAsync(Guid id, DateTimeOffset start, long queueId, string name, double expiry, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (rc, pid) = CurrentControl(id, start);
            var queue = await rc.CallAsync(pid, "vfs/queue", ct: ct).ConfigureAwait(false);
            if (!TrayTransferStatus.IsWaiting(queue, queueId, name)) throw new InvalidOperationException(L.Text("TrayNoLongerWaiting"));
            await rc.CallAsync(pid, "vfs/queue-set-expiry", new { id = queueId, expiry }, ct).ConfigureAwait(false);
            // The documented API does not stop a transfer that began during this request.
            if (expiry > 0)
            {
                var after = await rc.CallAsync(pid, "vfs/queue", ct: ct).ConfigureAwait(false);
                if (!TrayTransferStatus.IsWaiting(after, queueId, name, requireDeferred: true))
                    throw new InvalidOperationException(L.Text("TrayNoLongerWaiting"));
            }
        }
        finally { _gate.Release(); }
    }

    public async Task SetTransferLimitAsync(Guid id, DateTimeOffset start, string rate, CancellationToken ct = default)
    {
        if (rate is not ("1M" or "off")) throw new ArgumentException(nameof(rate));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (rc, pid) = CurrentControl(id, start);
            await rc.CallAsync(pid, "core/bwlimit", new { rate }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private (MountRcSession Rc, int Pid) CurrentControl(Guid id, DateTimeOffset start)
    {
        if (!_mounts.TryGetValue(id, out var runtime) || runtime.Status.ProcessStartedAt != start ||
            runtime.Status.ProcessId is not int pid || runtime.Rc is not { } rc || runtime.Host is null || runtime.Host.HasExited)
            throw new InvalidOperationException(L.Text("TrayUnavailable"));
        return (rc, pid);
    }

    // ANCHOR PENDING_UPLOADS: files rclone still has to write back, for one drive or all of them.
    // A drive that does not answer counts as zero, so the ordinary warning stays in place.
    public async Task<int> CountPendingUploadsAsync(Guid? id = null, CancellationToken ct = default)
    {
        int total = 0;
        foreach (var runtime in _mounts.Values)
        {
            if ((id is not null && runtime.Mapping.Id != id) || runtime.Mapping.ReadOnly || runtime.Mapping.CacheMode == VfsCacheMode.Off ||
                runtime.Host is not { } host || host.HasExited || runtime.Rc is not { } rc) continue;
            try { total += CountQueued(await rc.CallAsync(host.ProcessId, "vfs/queue", ct: ct).ConfigureAwait(false)); }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        return total;
    }

    public static int CountQueued(JsonElement queue) =>
        queue.ValueKind == JsonValueKind.Object && queue.TryGetProperty("queue", out var items) &&
        items.ValueKind == JsonValueKind.Array ? items.GetArrayLength() : 0;

    public string GetDisconnectWarning(Guid id)
    {
        if (!_mounts.TryGetValue(id, out var runtime) || runtime.Mapping.ReadOnly)
            return L.Text("CloseOpenFilesBeforeDisconnecting");
        return runtime.Mapping.CacheMode == VfsCacheMode.Off
            ? L.Text("CloseOpenFilesAndFinishTransfersWithoutA")
            : L.Text("CloseOpenFilesAndWaitForUploadsUpload");
    }

    public async Task ConnectAsync(DriveMapping mapping, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_engineChanging()) throw new InvalidOperationException(L.Text("TheRcloneEngineIsBeingChangedConnectAfterward"));
            var errors = MappingValidation.Validate(mapping,
                _mounts.Values.Where(x => x.Desired || x.Host is not null).Select(x => x.Mapping));
            if (errors.Count != 0) throw new ArgumentException(string.Join(Environment.NewLine, errors));

            if (_mounts.TryGetValue(mapping.Id, out var previous) && previous.Host is not null)
            {
                if (!previous.Host.HasExited)
                {
                    if (previous.Status.State == MountState.Connected && SameMountConfiguration(previous.Mapping, mapping))
                        return; // "Connect all" is safe and idempotent for unchanged live mappings.
                    throw new InvalidOperationException(L.Text("ThisMappingIsAlreadyActiveDisconnectBeforeMaking"));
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
                ScheduleReconnect(runtime, MountMessage.Raw(ex.Message));
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    // ANCHOR TRANSFER_RECOVERY: never kill a mount or delete its cache to cancel VFS I/O.
    // Stop/restart is a whole-mount operation and requires explicit UI confirmation.
    public async Task RecoverTransferMountAsync(Guid id, DateTimeOffset start, bool restart, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_mounts.TryGetValue(id, out var runtime) || runtime.Status.ProcessStartedAt != start ||
                runtime.Host is null || runtime.Host.HasExited)
                throw new InvalidOperationException(L.Text("TrayUnavailable"));
            await StopCoreAsync(runtime, ct).ConfigureAwait(false);
            if (!restart) return;
            ct.ThrowIfCancellationRequested();
            runtime.Desired = true;
            try { await StartCoreAsync(runtime, ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                runtime.Desired = false;
                await CancelStartAsync(runtime).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or
                                        JsonException or Win32Exception or TimeoutException)
            {
                ScheduleReconnect(runtime, MountMessage.Raw(ex.Message));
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
                throw new InvalidOperationException(L.Text("NotAllDrivesCouldBeDisconnectedRemainingActive") +
                    string.Join(" ", failures.Select(x => x.Message)));
        }
        finally { _gate.Release(); }
    }

    private async Task StartCoreAsync(MountRuntime runtime, CancellationToken cancellationToken)
    {
        if (_engineChanging()) throw new InvalidOperationException(L.Text("AnEngineChangeIsInProgress"));
        if (runtime.Host is not null && !runtime.Host.HasExited)
            throw new InvalidOperationException(L.Text("ThePreviousRcloneProcessIsStillActive"));
        runtime.Host?.Dispose();
        runtime.Host = null; runtime.Rc = null;
        if (IsDrivePresent(runtime.Mapping.DriveLetter))
        {
            runtime.Desired = false; // Never wait to take over a drive owned by another application.
            throw new InvalidOperationException(L.Text("DriveIsAlreadyInUse", runtime.Mapping.MountPoint));
        }
        var engine = _enginePath();
        if (string.IsNullOrWhiteSpace(engine) || !File.Exists(engine))
        {
            runtime.Desired = false;
            throw new FileNotFoundException(L.Text("SetUpAnRcloneEngineFirst"));
        }
        if (!File.Exists(_configPath))
        {
            runtime.Desired = false;
            throw new FileNotFoundException(L.Text("SetUpOnedriveOrImportAnRcloneConf"));
        }
        SetStatus(runtime, MountState.Connecting, MountMessage.Key("CheckingCloudFolder2"));
        var environment = _configEnvironment();
        var probe = await _runner.RunAsync(engine,
            ["lsjson", runtime.Mapping.RemoteSource, "--stat", "--no-modtime", "--no-mimetype",
                "--config", _configPath, "--ask-password=false", "--contimeout", "15s",
                "--timeout", "30s", "--retries", "1", "--low-level-retries", "1"],
            environment, timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken).ConfigureAwait(false);
        runtime.SignInExpired = probe.ExitCode != 0 && NativeLogDiagnostic.IsSignInExpired(probe.Error);
        if (runtime.SignInExpired)
        {
            runtime.Desired = false; // Retrying cannot repair a dead sign-in.
            throw new InvalidOperationException(L.Text("OnedriveSignInExpired"));
        }
        if (probe.ExitCode != 0)
            throw new InvalidOperationException(L.Text("TheCloudFolderCouldNotBeCheckedRclone", probe.ExitCode));
        using (var item = JsonDocument.Parse(probe.Output))
        {
            if (item.RootElement.ValueKind != JsonValueKind.Object ||
                !item.RootElement.TryGetProperty("IsDir", out var directory) || directory.ValueKind != JsonValueKind.True)
            {
                runtime.Desired = false;
                throw new InvalidOperationException(L.Text("TheSelectedCloudDestinationIsNotAnExisting"));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (_engineChanging()) throw new InvalidOperationException(L.Text("AnEngineChangeIsInProgress"));
        if (IsDrivePresent(runtime.Mapping.DriveLetter))
        {
            runtime.Desired = false;
            throw new InvalidOperationException(L.Text("DriveHasSinceBeenOccupiedElsewhere", runtime.Mapping.MountPoint));
        }
        Directory.CreateDirectory(_logDirectory);
        if (runtime.Mapping.CacheMode != VfsCacheMode.Off)
        {
            if (!Path.IsPathFullyQualified(runtime.Mapping.CacheDirectory)) throw new InvalidOperationException(L.Text("TheFileCacheRequiresAnAbsoluteLocalFolder"));
            Directory.CreateDirectory(runtime.Mapping.EffectiveCacheDirectory);
        }
        runtime.StartedAt = DateTimeOffset.UtcNow;
        var rc = MountRcSession.Create();
        runtime.Rc = rc;
        runtime.Host = WindowsMountHost.Start(engine,
            MountArguments.Build(runtime.Mapping, _configPath, Path.Combine(_logDirectory, runtime.Mapping.Id.ToString("N") + ".log"), rc.Address),
            rc.EnvironmentForMount(environment));
        SetStatus(runtime, MountState.Connecting, MountMessage.Key("MountingDrive"));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (runtime.Host.HasExited)
            {
                int? exit = runtime.Host.ExitCode;
                runtime.Host.Dispose();
                runtime.Host = null; runtime.Rc = null;
                runtime.LastExitCode = exit;
                throw new InvalidOperationException(L.Text("RcloneEndedTheMountCodeCheckWinfspAnd", exit));
            }
            if (IsExpectedMountPresent(runtime.Mapping))
            {
                runtime.ConnectedAt = DateTimeOffset.UtcNow;
                SetStatus(runtime, MountState.Connected, MountMessage.Key("DriveMounted"));
                return;
            }
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        // SEMANTIC ANCHOR: late-mount-detection. Do not report a living mount process
        // as failed merely because WinFsp/Explorer is late. The monitor keeps checking
        // the same owned process without starting another one or interrupting uploads.
        SetStatus(runtime, MountState.Connecting, MountMessage.Key("RcloneIsRunningContinuingToCheckDriveLetter"));
    }

    private async Task StopCoreAsync(MountRuntime runtime, CancellationToken cancellationToken)
    {
        runtime.Desired = false;
        if (runtime.Host is null)
        {
            SetStatus(runtime, MountState.Disconnected, MountMessage.Key("Disconnected"));
            return;
        }
        SetStatus(runtime, MountState.Disconnecting, MountMessage.Key("DisconnectingDrive2"));
        try
        {
            if (!await runtime.Host.StopGracefullyAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false))
                throw new TimeoutException(L.Text("RcloneForIsNotYetRespondingToThe", runtime.Mapping.MountPoint));
            runtime.LastExitCode = runtime.Host.ExitCode;
            runtime.Host.Dispose();
            runtime.Host = null; runtime.Rc = null;
            SetStatus(runtime, MountState.Disconnected, DisconnectedMessage(runtime.Mapping));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or
                                        TimeoutException or OperationCanceledException)
        {
            SetStatus(runtime, MountState.Error, ex is OperationCanceledException
                ? MountMessage.Key("DisconnectCanceledContinuingToMonitorProcessStatus")
                : MountMessage.Raw(ex.Message));
            throw;
        }
    }

    private async Task CancelStartAsync(MountRuntime runtime)
    {
        if (runtime.Host is null)
        {
            SetStatus(runtime, MountState.Disconnected, MountMessage.Key("ConnectionCanceled"));
            return;
        }
        try { await StopCoreAsync(runtime, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or TimeoutException)
        { SetStatus(runtime, MountState.Error, MountMessage.Key("ConnectionCanceledTheStartedProcessRemainsMonitored", ex.Message)); }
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
                                    runtime.Host = null; runtime.Rc = null;
                                    if (runtime.Desired)
                                        ScheduleReconnect(runtime, MountMessage.Key("RcloneExitedCode", runtime.LastExitCode));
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
                                            SetStatus(runtime, MountState.Connected, MountMessage.Key("DriveMounted"));
                                        }
                                        else if (DateTimeOffset.UtcNow - runtime.ConnectedAt > TimeSpan.FromMinutes(2))
                                            runtime.RetryCount = 0;
                                    }
                                    else if (runtime.Status.State == MountState.Connected)
                                        SetStatus(runtime, MountState.Error, MountMessage.Key("RcloneIsRunningButItsDriveIsNo"));
                                    else if (runtime.Status.State == MountState.Connecting &&
                                             DateTimeOffset.UtcNow - runtime.StartedAt > TimeSpan.FromSeconds(90))
                                        SetStatus(runtime, MountState.Error, MountMessage.Key("RcloneIsRunningButTheDriveIsStill"));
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
                        { ScheduleReconnect(runtime, MountMessage.Raw(ex.Message)); }
                    }
                }
                finally { _gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void ScheduleReconnect(MountRuntime runtime, MountMessage reason)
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
                MountMessage.Key("RetryingInS", reason, delay.TotalSeconds, runtime.RetryCount + 1, ReconnectDelays.Length));
        }
        else
        {
            runtime.Desired = false;
            SetStatus(runtime, MountState.Error, runtime.RetryCount >= ReconnectDelays.Length
                ? MountMessage.Key("AutomaticAttemptsExhaustedConnectManually", reason)
                : reason);
        }
    }

    private void SetStatus(MountRuntime runtime, MountState state, MountMessage message)
    {
        var next = new MountStatus(runtime.Mapping.Id, state, message.ToString(),
            runtime.Host?.ProcessId, runtime.LastExitCode) { Localization = message, ProcessStartedAt = runtime.Host is null ? null : runtime.StartedAt, SignInExpired = runtime.SignInExpired };
        if (next == runtime.Status) return;
        runtime.Status = next;
        StatusChanged?.Invoke(this, runtime.Status);
    }

    private static bool IsDrivePresent(string letter)
    {
        uint drives = GetLogicalDrives();
        if (drives == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), L.Text("WindowsDrivesCouldNotBeEnumerated"));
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

    private static MountMessage DisconnectedMessage(DriveMapping mapping) =>
        MountMessage.Key(mapping.CacheMode == VfsCacheMode.Off ? "Disconnected" : "DisconnectedCacheRetained");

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
        public MountRcSession? Rc;
        public bool Desired;
        public int RetryCount;
        public DateTimeOffset NextRetry;
        public DateTimeOffset ConnectedAt;
        public DateTimeOffset StartedAt;
        public int? LastExitCode;
        public bool SignInExpired;
        public MountStatus Status = new(mapping.Id, MountState.Disconnected, L.Text("Disconnected")) { Localization = MountMessage.Key("Disconnected") };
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
