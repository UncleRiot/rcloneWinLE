using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using RcloneWinLE.Core;
using RcloneWinLE.Services;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR PENDING_UPLOADS: every way of stopping a drive names the files that are still waiting.
    private async Task<string> WithPendingUploadsAsync(string message, Guid? id = null)
    {
        if (_mounts is null) return message;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5));
        int count;
        try { count = await _mounts.CountPendingUploadsAsync(id, limit.Token); }
        catch (OperationCanceledException) { return message; }
        return count == 0 ? message : L.Text("PendingUploadsCount", count) + Environment.NewLine + Environment.NewLine + message;
    }

    // Windows sign-out, restart and shutdown. Windows needs the answer at once, therefore the
    // short blocking wait; the queries never resume on the UI thread.
    private void Windows_SessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (_mounts is not { } mounts) return;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(3));
        Task<int> query = Task.Run(() => mounts.CountPendingUploadsAsync(null, limit.Token));
        try { if (!query.Wait(TimeSpan.FromSeconds(3.5))) return; }
        catch (AggregateException) { return; }
        nint window = new WindowInteropHelper(this).EnsureHandle();
        if (query.Result == 0) { ShutdownBlockReasonDestroy(window); return; }
        e.Cancel = true;
        string reason = L.Text("ShutdownPendingUploads", query.Result);
        ShutdownBlockReasonCreate(window, reason);
        _tray?.ShowBalloonTip(10000, L.Text("Rclonewinle"), reason, Forms.ToolTipIcon.Warning);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(nint window, string reason);

    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(nint window);
}
