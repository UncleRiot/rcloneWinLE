using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RcloneWinLE.Core;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

public partial class MainWindow
{
    private Icon? _trayBaseIcon, _trayCacheIcon, _trayErrorIcon;
    private Icon[]? _trayFrames, _trayCacheFrames;
    private TrayTransferWindow? _transferWindow;
    private System.Drawing.Point _trayStatusAnchor;
    private readonly System.Diagnostics.Stopwatch _transferClock = new();
    private const int TransferFrameCount = 60;
    private const int TransferFrameMs = 20;
    private DispatcherTimer? _transferPoll, _transferAnimation;
    private bool _readingTransfers, _trayCloudActive, _trayCacheActive;
    private IReadOnlyList<(Guid Id, DateTimeOffset Start, TrayTransferSnapshot? Snapshot)> _transferSnapshots = [];
    // Bounded numeric-only history; no filenames, mount IDs or paths are serialized.
    private readonly Queue<(Guid Id, DateTimeOffset Time, TransferDiagnostic Data)> _diagnosticSamples = new();

    private sealed record TransferViewState(IReadOnlyList<TrayTransfer> Items, bool Available, bool Debug,
        bool CacheRead, bool CacheWrite, bool Error, string[] Details, TrayDriveControl[] Controls);

    private (Guid Id, DateTimeOffset Start, TrayTransferSnapshot? Snapshot)[] CurrentTransferSnapshots() => ActiveTransferSessions()
        .Select(s => (s.Id, s.Start, Snapshot: _transferSnapshots.FirstOrDefault(x => x.Id == s.Id && x.Start == s.Start).Snapshot))
        .Select(s => (s.Id, s.Start, Snapshot: s.Snapshot is { } snapshot && DateTimeOffset.UtcNow - snapshot.Time <= TimeSpan.FromSeconds(8) ? snapshot : null)).ToArray();

    private string ProviderFor(DriveMapping mapping)
    {
        var remote = _remoteList.FirstOrDefault(r => r.Name == mapping.RemoteName);
        var type = remote is null ? null : MappingValidation.ResolveBackend(remote, _remoteList);
        return string.IsNullOrWhiteSpace(type) ? L.Text("TrayProviderUnknown") :
            type.Equals("onedrive", StringComparison.OrdinalIgnoreCase) ? "OneDrive" : type;
    }

    // ANCHOR TRAY_TRANSFER_PRESENTATION: both simulation and live telemetry use this single view.
    private TransferViewState TransferView()
    {
        if (TrayDebugEnabled?.IsChecked == true)
        {
            TrayTransfer upload = new("Report.pdf", TransferDirection.Upload, 42) { Provider = "OneDrive" };
            TrayTransfer download = new("Archive.zip", TransferDirection.Download, 73) { Provider = "OneDrive" };
            var state = (TrayDebugState?.SelectedItem as ComboBoxItem)?.Tag as string;
            return new(state switch
            {
                "upload" => new[] { upload }, "download" => new[] { download }, "mixed" => new[] { upload, download },
                "unknown" => new[] { new TrayTransfer("Document.docx", TransferDirection.Unknown, null) },
                "waiting" => new[] { upload with { Phase = TransferPhase.Waiting, Percent = null } },
                "error" => new[] { upload with { Phase = TransferPhase.Failed, Percent = null } }, _ => Array.Empty<TrayTransfer>()
            }, state != "unavailable", true, state == "cacheRead", state == "cacheWrite", state == "error", [], []);
        }
        var current = CurrentTransferSnapshots();
        List<TrayTransfer> items = [];
        List<string> details = [];
        List<TrayDriveControl> controls = [];
        foreach (var session in current)
        {
            var mapping = _settings.Mappings.FirstOrDefault(m => m.Id == session.Id);
            if (mapping is null) continue;
            string provider = ProviderFor(mapping);
            string prefix = mapping.MountPoint + " · ";
            controls.Add(new(session.Id, session.Start, mapping.MountPoint, session.Snapshot?.RcAvailable == true));
            if (session.Snapshot is not { } snapshot)
            {
                details.Add(prefix + L.Text("TrayUnavailable"));
                continue;
            }
            items.AddRange(snapshot.Transfers.Select(i => i with { Provider = provider }));
            List<string> activity = [];
            if (snapshot.CacheRead) activity.Add(L.Text("TrayCacheRead"));
            if (snapshot.CacheWrite) activity.Add(L.Text("TrayCacheWrite"));
            if (!snapshot.CacheTelemetryAvailable) activity.Add(L.Text("TrayCacheUnavailable"));
            if (snapshot.Error) activity.Add(L.Text("TrayError"));
            if (!snapshot.RcAvailable) activity.Add(L.Text("TrayUnavailable"));
            if (mapping.CacheMode != VfsCacheMode.Off) activity.Add(L.Text(snapshot.CachePathVerified switch
            {
                true => "TrayCachePathVerified", false => "TrayCachePathMismatch", _ => "TrayCachePathUnknown"
            }));
            if (activity.Count > 0) details.Add(prefix + string.Join(" · ", activity));
            if (snapshot.Diagnostic is { } d && (d.Active > 0 || d.InactiveReads > 0))
            {
                if (d.BytesPerSecond is long rate) details.Add(prefix + L.Text("TrayMeasuredSpeed", rate));
                if (d.Stalled > 0) details.Add(prefix + L.Text("TrayStalledCount", d.Stalled, d.MaxNoProgressSeconds));
                if (d.NativeLog is { } n && (n.FingerprintInvalidations > 0 || n.FingerprintDirtyConflicts > 0 || n.CacheMetadataErrors > 0))
                    details.Add(prefix + L.Text("TrayFingerprintEvents", n.FingerprintInvalidations, n.FingerprintDirtyConflicts, n.CacheMetadataErrors));
            }
        }
        return new(items.OrderBy(i => i.Phase == TransferPhase.InactiveRead).ToArray(), current.All(s => s.Snapshot?.RcAvailable == true && s.Snapshot.CacheTelemetryAvailable), false,
            current.Any(s => s.Snapshot?.CacheRead == true), current.Any(s => s.Snapshot?.CacheWrite == true),
            current.Any(s => s.Snapshot?.Error == true), details.ToArray(), controls.ToArray());
    }

    private (Guid Id, DateTimeOffset Start)[] ActiveTransferSessions() => _settings.Mappings
        .Select(m => _mounts?.GetStatus(m.Id)).Where(s => s?.ProcessId is not null && s.ProcessStartedAt is not null)
        .Select(s => (s!.MappingId, s.ProcessStartedAt!.Value)).ToArray();

    private void StartTransferTray()
    {
        _transferPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _transferPoll.Tick += async (_, _) => await PollTransfersAsync();
        _transferPoll.Start();
        _transferAnimation = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(TransferFrameMs) };
        _transferAnimation.Tick += (_, _) => DrawTransferFrame();
    }

    private async Task PollTransfersAsync()
    {
        if (_readingTransfers || _tray is null || _mounts is not { } mounts) return;
        _readingTransfers = true;
        try
        {
            var sessions = ActiveTransferSessions();
            var result = await Task.Run(() => Task.WhenAll(sessions.Select(async s =>
                (s.Id, s.Start, Snapshot: await mounts.ReadTransferSnapshotAsync(s.Id, s.Start).ConfigureAwait(false)))));
            if (_tray is null) return;
            _transferSnapshots = result;
            var now = DateTimeOffset.UtcNow;
            foreach (var sample in result)
            {
                var data = sample.Snapshot?.Diagnostic ?? new TransferDiagnostic(false, false, null, null, 0, 0, 0, null, null, null, null, null, []);
                _diagnosticSamples.Enqueue((sample.Id, now, data));
            }
            while (_diagnosticSamples.Count > 600 || (_diagnosticSamples.TryPeek(out var first) && first.Time < now.AddMinutes(-10)))
                _diagnosticSamples.Dequeue();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException)
        {
            _transferSnapshots = [];
        }
        finally { _readingTransfers = false; }
        if (_tray is not null) { RefreshTransferTray(); RefreshCacheOverrides(); }
    }

    private void TrayDebug_Changed(object sender, RoutedEventArgs e) => RefreshTransferTray();

    private static string DirectionLabel(TrayTransfer item)
    {
        string provider = string.IsNullOrWhiteSpace(item.Provider) ? L.Text("TrayProviderUnknown") : item.Provider;
        if (item.Phase == TransferPhase.InactiveRead) return L.Text("TrayInactiveRead", item.NoProgressSeconds);
        if (item.Stalled) return L.Text("TrayStalled", item.NoProgressSeconds);
        return item.Phase switch
        {
            TransferPhase.Waiting => L.Text("TrayWaitingUpload"), TransferPhase.Failed => L.Text("TrayFailed"),
            TransferPhase.Cancelled => L.Text("TrayCancelled"), _ => item.Direction switch
            {
                TransferDirection.Upload => L.Text("TrayUploadingTo", provider), TransferDirection.Download => L.Text("TrayDownloadingFrom", provider),
                _ => L.Text("TrayUnknownDirection")
            }
        };
    }

    private static string TransferSummary(TransferViewState view)
    {
        List<string> parts = [];
        if (view.Items.Any(x => x.Stalled)) parts.Add(L.Text("TrayStallSummary"));
        if (view.Error) parts.Add(L.Text("TrayError"));
        var active = view.Items.Where(x => x.Phase == TransferPhase.Active).ToArray();
        if (active.Length == 1) parts.Add(DirectionLabel(active[0]) + (active[0].Percent is int p ? $" · {p}%" : ""));
        else if (active.Length > 1) parts.Add(L.Text("TrayActiveCount", active.Length));
        if (view.Items.Any(x => x.Phase == TransferPhase.InactiveRead)) parts.Add(L.Text("TrayInactiveReads", view.Items.Count(x => x.Phase == TransferPhase.InactiveRead)));
        if (view.CacheWrite) parts.Add(L.Text("TrayCacheWrite"));
        if (view.CacheRead) parts.Add(L.Text("TrayCacheRead"));
        if (view.Items.Any(x => x.Phase == TransferPhase.Waiting)) parts.Add(L.Text("TrayWaitingUpload"));
        if (view.Items.Any(x => x.Phase == TransferPhase.Cancelled)) parts.Add(L.Text("TrayCancelled"));
        if (parts.Count == 0) parts.Add(L.Text(view.Available ? "TrayIdle" : "TrayUnavailable"));
        return string.Join(" · ", parts);
    }

    private async Task ChangeUploadExpiryAsync(TrayTransfer item, bool defer)
    {
        if (_mounts is null || item.QueueId is not long id || item.Phase != TransferPhase.Waiting || TrayDebugEnabled?.IsChecked == true)
            throw new InvalidOperationException(L.Text("TrayUnavailable"));
        await _mounts.SetUploadExpiryAsync(item.MappingId, item.Session, id, item.FullPath, defer ? 900 : -1000000000);
        await PollTransfersAsync();
    }

    private async Task ChangeTransferLimitAsync(TrayDriveControl drive, string rate)
    {
        if (_mounts is null || TrayDebugEnabled?.IsChecked == true) throw new InvalidOperationException(L.Text("TrayUnavailable"));
        await _mounts.SetTransferLimitAsync(drive.Id, drive.Start, rate);
        await PollTransfersAsync();
    }

    private async Task RecoverTransferMountAsync(TrayDriveControl drive, bool restart)
    {
        if (_mounts is not { } mounts || _vm.IsBusy || TrayDebugEnabled?.IsChecked == true)
            throw new InvalidOperationException(L.Text("TrayUnavailable"));
        string message = L.Text(restart ? "TrayRetryMountWarning" : "TrayStopMountWarning", drive.Drive) +
            Environment.NewLine + mounts.GetDisconnectWarning(drive.Id);
        if (AppDialogs.Show(_transferWindow, message, L.Text("TrayTransferStatus"), MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            throw new OperationCanceledException(L.Text("OperationCanceled"));
        await mounts.RecoverTransferMountAsync(drive.Id, drive.Start, restart);
        await PollTransfersAsync();
    }

    private async void ExportTransferDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        // Export only explicitly allowlisted primitive DTOs. IDs are used solely to group
        // samples locally and are replaced by ephemeral sequential numbers in the report.
        await PollTransfersAsync();
        var now = DateTimeOffset.UtcNow;
        var samples = _diagnosticSamples.Where(s => s.Time >= now.AddMinutes(-10)).ToArray();
        if (samples.Length == 0)
        {
            AppDialogs.Show(this, L.Text("TrayDiagnosticEmpty"), L.Text("TrayDiagnosticExport"));
            return;
        }
        var report = new { Schema = 6, AppVersion = AppIdentity.CurrentVersion.ToString(),
            Drives = samples.GroupBy(s => s.Id).Select((g, index) => new { Drive = index + 1,
                Samples = g.Select(s => new { SecondsAgo = Math.Max(0, (int)(now - s.Time).TotalSeconds), s.Data }).ToArray() }).ToArray() };
        string? path = AppPathPicker.SaveFile(this, L.Text("TrayDiagnosticExport"), "JSON (*.json)|*.json",
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "rcloneWinLE-transfer-diagnostic.json", ".json");
        if (path is null) return;
        try
        {
            await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            AppDialogs.Show(this, L.Text("TrayDiagnosticSaved"), L.Text("TrayDiagnosticExport"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AppDialogs.Show(this, L.Text("TrayOperationFailed", ex.Message), L.Text("TrayDiagnosticExport"), MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void RefreshTransferTray(bool includeHiddenWindow = false)
    {
        if (_tray is null || _trayBaseIcon is null) return;
        var view = TransferView();
        string summary = TransferSummary(view);
        string text = (view.Debug ? L.Text("TrayDebug") + ": " : "rcloneWinLE: ") + summary;
        text = text.Length > 63 ? text[..63] : text;
        if (_tray.Text != text) _tray.Text = text;
        _trayCloudActive = !view.Error && view.Items.Any(x => x.Phase == TransferPhase.Active);
        _trayCacheActive = !view.Error && (view.CacheRead || view.CacheWrite);
        if (view.Error)
        {
            _transferAnimation?.Stop(); _transferClock.Stop();
            SetTrayIcon(_trayErrorIcon ??= BuildStatusIcon(_trayBaseIcon, error: true));
        }
        else if (_trayCloudActive || _trayCacheActive)
        {
            if (_trayCacheActive) _trayCacheIcon ??= BuildStatusIcon(_trayBaseIcon, error: false);
            if (_trayCloudActive) _trayFrames ??= BuildTransferFrames(_trayBaseIcon);
            if (_trayCloudActive && _trayCacheActive) _trayCacheFrames ??= BuildTransferFrames(_trayCacheIcon!);
            if (SystemParameters.ClientAreaAnimation && _transferAnimation is not null)
            {
                if (!_transferAnimation.IsEnabled) { _transferClock.Restart(); _transferAnimation.Start(); }
            }
            else { _transferAnimation?.Stop(); _transferClock.Reset(); }
            DrawTransferFrame();
        }
        else
        {
            _transferAnimation?.Stop(); _transferClock.Stop(); SetTrayIcon(_trayBaseIcon);
        }
        if (_transferWindow is { } window && (window.IsVisible || includeHiddenWindow))
            window.UpdateStatus(view.Items, view.Available, view.Debug, summary, DirectionLabel, view.Details, view.Controls);
    }

    private void SetTrayIcon(Icon icon) { if (_tray is not null && !ReferenceEquals(_tray.Icon, icon)) _tray.Icon = icon; }

    private void DrawTransferFrame()
    {
        if (_trayBaseIcon is null) return;
        bool blink = _trayCacheActive && (_transferClock.ElapsedMilliseconds / 450 % 2 == 0);
        if (_trayCloudActive)
        {
            var frames = blink ? _trayCacheFrames : _trayFrames;
            if (frames is { Length: > 0 }) SetTrayIcon(frames[(int)(_transferClock.ElapsedMilliseconds / TransferFrameMs % frames.Length)]);
        }
        else if (_trayCacheActive) SetTrayIcon(blink ? _trayCacheIcon! : _trayBaseIcon);
    }

    private void ShowTransferStatus()
    {
        if (_tray is null) return;
        if (_transferWindow is { IsVisible: true } visible) { visible.Dismiss(); return; }
        if (_transferWindow is null)
        {
            var created = new TrayTransferWindow(_trayStatusAnchor, ChangeUploadExpiryAsync, ChangeTransferLimitAsync, RecoverTransferMountAsync);
            _transferWindow = created;
            created.Closed += (_, _) => { if (ReferenceEquals(_transferWindow, created)) _transferWindow = null; };
        }
        var window = _transferWindow;
        window.PrepareToShow(_trayStatusAnchor);
        RefreshTransferTray(includeHiddenWindow: true);
        window.ShowNearTray();
    }

    private static Icon BuildStatusIcon(Icon original, bool error)
    {
        using var bitmap = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.DrawIcon(original, new Rectangle(0, 0, 32, 32));
            if (error)
            {
                using var brush = new SolidBrush(Color.FromArgb(230, 35, 40));
                using var border = new Pen(Color.White, 1.5f);
                graphics.FillEllipse(brush, 15, 15, 16, 16);
                graphics.DrawEllipse(border, 15, 15, 16, 16);
                graphics.DrawLine(border, 23, 18, 23, 24);
                graphics.DrawLine(border, 23, 26, 23, 28);
            }
        }
        if (!error)
        {
            // ANCHOR TRAY_CACHE_TINT: tint only the light inner drive glyph;
            // keep the blue background, dark glyph details and transparency intact.
            for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.A == 0 || c.R < 150 || c.B - c.R > 80 || c.G - c.R > 55) continue;
                double strength = Math.Clamp((c.R - 135) / 100.0, 0.0, 1.0);
                bitmap.SetPixel(x, y, Color.FromArgb(c.A,
                    c.R - (int)Math.Round(65 * strength),
                    c.G - (int)Math.Round(8 * strength),
                    c.B - (int)Math.Round(65 * strength)));
            }
        }
        return CloneIcon(bitmap);
    }

    private static Icon CloneIcon(Bitmap bitmap)
    {
        IntPtr handle = bitmap.GetHicon();
        try { using var borrowed = System.Drawing.Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }

    private static Icon[] BuildTransferFrames(Icon original)
    {
        var frames = new List<Icon>();
        try
        {
            for (int i = 0; i < TransferFrameCount; i++)
            {
                using var bitmap = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using var graphics = Graphics.FromImage(bitmap);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.DrawIcon(original, new Rectangle(0, 0, 32, 32));
                using var background = new SolidBrush(Color.FromArgb(22, 31, 25));
                graphics.FillEllipse(background, 8, 8, 24, 24);
                using var track = new Pen(Color.FromArgb(57, 78, 64), 3.8f);
                graphics.DrawEllipse(track, 12, 12, 16, 16);
                using var pen = new Pen(Color.FromArgb(48, 240, 92), 3.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                graphics.DrawArc(pen, 12, 12, 16, 16, i * (360f / TransferFrameCount), 245);
                frames.Add(CloneIcon(bitmap));
            }
            return frames.ToArray();
        }
        catch { foreach (var frame in frames) frame.Dispose(); throw; }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    private void DisposeTray()
    {
        _transferPoll?.Stop(); _transferAnimation?.Stop(); _transferClock.Stop();
        _transferWindow?.ClosePermanently(); _transferWindow = null;
        if (_tray is not null) { _tray.Visible = false; _tray.ContextMenuStrip?.Dispose(); _tray.Dispose(); _tray = null; }
        if (_trayFrames is not null) foreach (var frame in _trayFrames) frame.Dispose();
        if (_trayCacheFrames is not null) foreach (var frame in _trayCacheFrames) frame.Dispose();
        _trayFrames = null; _trayCacheFrames = null; _trayCacheIcon?.Dispose(); _trayCacheIcon = null;
        _trayErrorIcon?.Dispose(); _trayErrorIcon = null; _trayBaseIcon?.Dispose(); _trayBaseIcon = null;
    }
}
