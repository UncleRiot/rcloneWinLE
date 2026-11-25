using System.Reflection;
using System.Runtime.InteropServices;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.Checks;

/// <summary>
/// Portable checks of the Windows launch contract. They do not load Windows DLLs,
/// mount a drive or claim that the real WinFsp/console lifecycle has been tested.
/// </summary>
public static class MountChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        check(WindowsMountHost.QuoteArgument("") == "\"\"", "Windows argv preserves an empty argument");
        check(WindowsMountHost.QuoteArgument("remote:path with space") == "\"remote:path with space\"",
            "Windows argv keeps a path containing spaces together");
        check(WindowsMountHost.QuoteArgument("a\"b") == "\"a\\\"b\"",
            "Windows argv escapes an embedded quote");
        check(WindowsMountHost.QuoteArgument("C:\\folder\\") == "\"C:\\folder\\\\\"",
            "Windows argv preserves the trailing directory separator");
        check(WindowsMountHost.QuoteArgument("a\\\"b") == "\"a\\\\\\\"b\"",
            "Windows argv preserves a backslash before a quote");
        check(WindowsMountHost.QuoteArgument("$(calc) & ;") == "\"$(calc) & ;\"",
            "Shell syntax stays literal data in the Windows argument");
        check(WindowsMountHost.TryHandleControlCommand([]) is null,
            "Normal startup bypasses the internal stop helper");
        // The malformed PID is rejected before any Windows API call, on every OS.
        check(WindowsMountHost.TryHandleControlCommand(["--signal-mount-stop", "bogus", "42"]) == 2,
            "Malformed stop-helper invocation is rejected");

        var jobType = typeof(WindowsMountHost).GetNestedType("JobExtendedLimitInformation", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The native job structure was not found.");
        check(Marshal.SizeOf(jobType) == (IntPtr.Size == 8 ? 144 : 112),
            "Job-limit structure matches the Windows ABI size");
        var startupType = typeof(WindowsMountHost).GetNestedType("StartupInfo", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The native startup structure was not found.");
        check(Marshal.SizeOf(startupType) == (IntPtr.Size == 8 ? 104 : 68),
            "Process-start structure matches the Windows ABI size");

        await using var service = new MountService(new RcloneProcessRunner(), () => "", "",
            () => new Dictionary<string, string>(), "");
        check(!service.HasRunningMounts, "An idle mount service has no active or pending mounts");
        check(service.GetStatus(Guid.NewGuid()).State == MountState.Disconnected,
            "An unknown mapping has disconnected status");
        // Awaiting DisposeAsync also checks that cancellation of an idle monitor
        // completes without propagating OperationCanceledException to the caller.
    }
}
