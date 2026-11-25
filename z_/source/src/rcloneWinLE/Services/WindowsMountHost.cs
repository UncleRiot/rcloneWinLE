// SPDX-License-Identifier: Apache-2.0
// rcloneWinLE: Windows process lifecycle adapted from Rclone UI's process orchestration.
// Changed: isolated hidden consoles and Ctrl+C replace the upstream forced taskkill path.
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RcloneWinLE.Services;

/// <summary>
/// Owns one rclone mount process. A private hidden console permits a real Ctrl+C
/// without an HTTP endpoint or signalling unrelated rclone/console processes.
/// </summary>
internal sealed class WindowsMountHost : IDisposable
{
    private const uint CreateNewConsole = 0x00000010;
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint StartfUseShowWindow = 0x00000001;
    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 258;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const string ControlCommand = "--signal-mount-stop";
    private readonly SafeProcessHandle _handle;
    private readonly SafeFileHandle _crashCleanupJob;
    private readonly long _creationTime;
    private bool _disposed;

    private WindowsMountHost(SafeProcessHandle handle, SafeFileHandle crashCleanupJob, int processId, long creationTime)
    {
        _handle = handle;
        _crashCleanupJob = crashCleanupJob;
        ProcessId = processId;
        _creationTime = creationTime;
    }

    public int ProcessId { get; }

    public bool HasExited
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var result = WaitForSingleObject(_handle, 0);
            return result switch
            {
                WaitObject0 => true,
                WaitTimeout => false,
                _ => throw new Win32Exception(Marshal.GetLastWin32Error())
            };
        }
    }

    public int? ExitCode
    {
        get
        {
            if (!HasExited) return null;
            if (!GetExitCodeProcess(_handle, out var code))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return unchecked((int)code);
        }
    }

    public static WindowsMountHost Start(
        string executable,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable)) throw new FileNotFoundException("Rclone-Engine nicht gefunden.", executable);

        // SEMANTIC ANCHOR: mount-console-isolation
        // CREATE_NO_WINDOW / rclone --no-console would remove the console required
        // for graceful Ctrl+C. CREATE_NEW_CONSOLE + SW_HIDE keeps it private/hidden.
        var command = new StringBuilder(QuoteArgument(executable));
        foreach (var argument in arguments)
            command.Append(' ').Append(QuoteArgument(argument));
        if (command.Length >= 32767)
            throw new ArgumentException("Die Rclone-Befehlszeile ist zu lang.", nameof(arguments));

        var (nativeEnvironment, environmentByteCount) = CreateEnvironmentBlock(environment);
        SafeFileHandle? crashCleanupJob = null;
        var jobOwnershipTransferred = false;
        try
        {
            crashCleanupJob = CreateCrashCleanupJob();
            var startup = new StartupInfo
            {
                Size = Marshal.SizeOf<StartupInfo>(),
                Flags = StartfUseShowWindow,
                ShowWindow = 0 // SW_HIDE, applied before the console is displayed.
            };
            if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero,
                    false, CreateNewConsole | CreateUnicodeEnvironment | CreateSuspended,
                    nativeEnvironment, Path.GetDirectoryName(executable), ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Rclone konnte nicht gestartet werden.");

            var process = new SafeProcessHandle(info.Process, ownsHandle: true);
            var resumed = false;
            try
            {
                if (!GetProcessTimes(process, out var created, out _, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Startzeit des Rclone-Prozesses konnte nicht ermittelt werden.");
                if (!AssignProcessToJobObject(crashCleanupJob, process))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Die Rclone-Prozessüberwachung konnte nicht eingerichtet werden.");
                var host = new WindowsMountHost(process, crashCleanupJob, checked((int)info.ProcessId), created);
                if (ResumeThread(info.Thread) == uint.MaxValue)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Rclone konnte nicht fortgesetzt werden.");
                resumed = true;
                jobOwnershipTransferred = true;
                return host;
            }
            catch
            {
                // This cleanup is confined to launch failure BEFORE rclone executes;
                // it cannot interrupt a mounted drive or a file transfer.
                if (!resumed) TerminateProcess(process, 1);
                process.Dispose();
                throw;
            }
            finally
            {
                CloseHandle(info.Thread);
            }
        }
        finally
        {
            // The environment can hold the config password. Do not retain its native copy.
            Marshal.Copy(new byte[environmentByteCount], 0, nativeEnvironment, environmentByteCount);
            Marshal.FreeHGlobal(nativeEnvironment);
            if (!jobOwnershipTransferred) crashCleanupJob?.Dispose();
        }
    }

    public async Task<bool> StopGracefullyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (HasExited) return true;
        var hostPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Der Anwendungspfad konnte nicht ermittelt werden.");
        var start = new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(hostPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var assembly = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrEmpty(assembly))
                throw new InvalidOperationException("Die Anwendung muss über rcloneWinLE.exe gestartet werden.");
            start.ArgumentList.Add(assembly);
        }
        start.ArgumentList.Add(ControlCommand);
        start.ArgumentList.Add(ProcessId.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(_creationTime.ToString(CultureInfo.InvariantCulture));
        using var helper = Process.Start(start)
            ?? throw new InvalidOperationException("Der Helfer zum Trennen konnte nicht gestartet werden.");
        var stdout = helper.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = helper.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await helper.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (helper.ExitCode != 0 && !HasExited)
                throw new InvalidOperationException($"Rclone hat das Trennsignal nicht erhalten (Code {helper.ExitCode}). Der Prozess bleibt aktiv.");

            // SEMANTIC ANCHOR: graceful-mount-stop
            // Timeout/cancellation NEVER falls back to Kill/taskkill. Cache files are never deleted.
            while (!HasExited)
                await Task.Delay(150, limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HasExited;
        }
    }

    /// <summary>Call in Main before WPF, single-instance locks or any startup work.</summary>
    public static int? TryHandleControlCommand(string[] args)
    {
        if (args.Length == 0 || args[0] != ControlCommand) return null;
        if (!OperatingSystem.IsWindows() || args.Length != 3 ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0 ||
            !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var created)) return 2;

        using var target = OpenProcess(QueryLimitedInformation | Synchronize, false, checked((uint)pid));
        if (target.IsInvalid) return Marshal.GetLastWin32Error() == 87 ? 0 : 3;
        if (WaitForSingleObject(target, 0) == WaitObject0) return 0;
        if (!GetProcessTimes(target, out var actualCreated, out _, out _, out _) || actualCreated != created)
            return 4; // Refuse a reused PID / unrelated process.

        FreeConsole(); // This is a short-lived helper, never the main WPF process.
        if (!AttachConsole(checked((uint)pid)))
            return WaitForSingleObject(target, 0) == WaitObject0 ? 0 : 5;
        if (!SetConsoleCtrlHandler(IntPtr.Zero, true)) return 6;
        if (!GenerateConsoleCtrlEvent(0, 0)) return 7;
        // The helper exits with this private console still attached; detaching would
        // reset its Ctrl+C ignore handler while the signal is being delivered.
        WaitForSingleObject(target, 1000);
        return 0;
    }

    private static (IntPtr Block, int Bytes) CreateEnvironmentBlock(IReadOnlyDictionary<string, string> overrides)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value &&
                !key.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase))
                values[key] = value;
        }
        foreach (var (key, value) in overrides)
        {
            if (string.IsNullOrEmpty(key) || key.Contains('=') || key.Contains('\0') || value.Contains('\0'))
                throw new ArgumentException("Ungültige Rclone-Umgebungsvariable.", nameof(overrides));
            values[key] = value;
        }
        values["RCLONE_ASK_PASSWORD"] = "false";
        var environment = new StringBuilder();
        foreach (var (key, value) in values)
            environment.Append(key).Append('=').Append(value).Append('\0');
        environment.Append('\0');
        return (Marshal.StringToHGlobalUni(environment.ToString()), checked((environment.Length + 1) * sizeof(char)));
    }

    // CreateProcess receives a single mutable command line. Escape the Windows argv
    // grammar, not cmd.exe/PowerShell; no shell or command expansion is involved.
    internal static string QuoteArgument(string argument)
    {
        if (argument.Contains('\0')) throw new ArgumentException("NUL ist in Argumenten nicht erlaubt.");
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\') { slashes++; continue; }
            if (character == '"')
            {
                result.Append('\\', slashes * 2 + 1).Append('"');
                slashes = 0;
                continue;
            }
            result.Append('\\', slashes).Append(character);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        // Closing a job with a live child would terminate it. Ordinary cleanup must
        // therefore refuse until the Ctrl+C path / observed process exit completed.
        if (!HasExited) throw new InvalidOperationException("Ein aktiver Mount muss vor dem Freigeben kontrolliert getrennt werden.");
        _disposed = true;
        _handle.Dispose();
        _crashCleanupJob.Dispose();
    }

    private static SafeFileHandle CreateCrashCleanupJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error, "Die Rclone-Prozessüberwachung konnte nicht erstellt werden.");
        }
        // SEMANTIC ANCHOR: crash-only-process-cleanup
        // This prevents orphan mounts after abnormal app termination. It is NOT a
        // normal stop path and cannot promise lossless uncached writes on a crash.
        var limits = new JobExtendedLimitInformation
        {
            Basic = new JobBasicLimitInformation { LimitFlags = 0x00002000 } // KILL_ON_JOB_CLOSE
        };
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobExtendedLimitInformation>()))
        {
            var error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error, "Die Rclone-Prozessüberwachung konnte nicht konfiguriert werden.");
        }
        return job;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimitInformation
    {
        public JobBasicLimitInformation Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass,
        ref JobExtendedLimitInformation information, uint informationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags, IntPtr environment, string? currentDirectory,
        ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creationTime,
        out long exitTime, out long kernelTime, out long userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
}
