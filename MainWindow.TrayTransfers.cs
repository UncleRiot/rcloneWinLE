using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RcloneWinLE.Core;
using RcloneWinLE.Services;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

public partial class MainWindow
{
    private Icon? _trayBaseIcon;
    private TrayTransferWindow? _transferWindow;
    private TransferStatusView? _liveView;
    private System.Drawing.Point _trayStatusAnchor;
    private DispatcherTimer? _transferPoll;
    private bool _readingTransfers;
    private readonly UploadEstimate _uploadEstimate = new();
    private UploadTotal? _uploadTotal;
    private IReadOnlyList<(Guid Id, DateTimeOffset Start, TrayTransferSnapshot? Snapshot)> _transferSnapshots = [];
    // Bounded numeric-only history; no filenames, mount IDs or paths are serialized.
    private readonly Queue<(Guid Id, DateTimeOffset Time, TransferDiagnostic Data)> _diagnosticSamples = new();

    private sealed record TransferViewState(IReadOnlyList<TrayTransfer> Items, bool Available, bool Debug,
        bool CacheRead, bool CacheWrite, bool Error, string[] Details, TrayDriveControl[] Controls)
    {
        public string Total { get; init; } = "";
        public bool Moving { get; init; }
    }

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
            }, state != "unavailable", true, state == "cacheRead", state == "cacheWrite", state == "error", [], [])
            { Total = state is "upload" or "mixed" ? UploadTotalText(new(12, 1_500_000_000, TimeSpan.FromMinutes(8), false)) : "" };
        }
        var current = CurrentTransferSnapshots();
        List<TrayTransfer> items = [];
        List<string> details = [];
        List<TrayDriveControl> controls = [];
        List<string> moves = [];
        foreach (var session in current)
        {
            var mapping = _settings.Mappings.FirstOrDefault(m => m.Id == session.Id);
            if (mapping is null) continue;
            string provider = ProviderFor(mapping);
            string prefix = mapping.MountPoint + " · ";
            controls.Add(new(session.Id, session.Start, mapping.MountPoint, session.Snapshot?.RcAvailable == true));
            var unconfirmed = Unconfirmed(mapping.Id);
            var lost = unconfirmed.Where(u => u.Phase == "missing").ToList();
            if (lost.Count > 0) details.Add(prefix + L.Text("UploadMissing", lost.Count, string.Join(", ", lost.Take(5).Select(u => u.Path))));
            if (unconfirmed.Count > lost.Count) details.Add(prefix + L.Text("UploadVerifying", unconfirmed.Count - lost.Count));
            if (session.Snapshot is not { } snapshot)
            {
                details.Add(prefix + L.Text("TrayUnavailable"));
                continue;
            }
            items.AddRange(snapshot.Transfers.Select(i => i with { Provider = provider }));
            if (snapshot.RecentMoves > 0) moves.Add(L.Text("TrayMoving", mapping.MountPoint, provider, snapshot.RecentMoves));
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
            current.Any(s => s.Snapshot?.Error == true || Journal.For(s.Id).Any(e => e.Missing)), details.ToArray(), controls.ToArray())
        { Total = string.Join(Environment.NewLine, moves.Prepend(UploadTotalText(_uploadTotal)).Where(t => t.Length > 0)), Moving = moves.Count > 0 };
    }

    private (Guid Id, DateTimeOffset Start)[] ActiveTransferSessions() => _settings.Mappings
        .Select(m => _mounts?.GetStatus(m.Id)).Where(s => s?.ProcessId is not null && s.ProcessStartedAt is not null)
        .Select(s => (s!.MappingId, s.ProcessStartedAt!.Value)).ToArray();

    private void StartTransferTray()
    {
        _statusFeed = new StatusFeed();
        _checkPipe = new CheckPipe(CheckRemoteAsync);
        _transferPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _transferPoll.Tick += async (_, _) => await PollTransfersAsync();
        _transferPoll.Start();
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
            _uploadTotal = _uploadEstimate.Observe(result.SelectMany(s => s.Snapshot?.Transfers ?? []).ToArray(),
                result.All(s => s.Snapshot?.RcAvailable == true), DateTimeOffset.UtcNow);
            await RecordTransfersAsync(result.SelectMany(s => s.Snapshot?.Completed ?? []).ToArray());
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
            _uploadTotal = _uploadEstimate.Observe([], false, DateTimeOffset.UtcNow);
        }
        finally { _readingTransfers = false; }
        PublishStatus();
        _ = CheckUploadsAsync();
        if (_tray is not null) { RefreshTransferTray(); }
    }

    private void TrayDebug_Changed(object sender, RoutedEventArgs e) => RefreshTransferTray();

    private static string UploadTotalText(UploadTotal? total)
    {
        if (total is null) return "";
        List<string> parts = [L.Text("TrayUploadsOpen", total.Files)];
        if (total.Bytes is long bytes)
            parts.Add(bytes >= 1_000_000_000 ? $"{bytes / 1e9:N1} GB" : $"{Math.Ceiling(bytes / 1e6):N0} MB");
        if (total.Left is { } left)
        {
            // Rounded up and coarse on purpose: an estimate must not look exact.
            int minutes = (int)Math.Ceiling(left.TotalMinutes);
            if (minutes >= 60) minutes = (int)Math.Ceiling(minutes / 5.0) * 5;
            parts.Add(left.TotalSeconds < 60 ? L.Text("TrayTimeLeftShort")
                : minutes < 60 ? L.Text("TrayTimeLeftMinutes", minutes)
                : L.Text("TrayTimeLeftHours", minutes / 60, minutes % 60));
        }
        else if (total.Calculating) parts.Add(L.Text("TrayTimeCalculating"));
        return string.Join(" · ", parts);
    }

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
        if (view.Moving && active.Length == 0) parts.Add(L.Text("TrayMovingSummary"));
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
            Environment.NewLine + await WithPendingUploadsAsync(mounts.GetDisconnectWarning(drive.Id), drive.Id);
        if (AppDialogs.Show(_transferWindow is { IsVisible: true } flyout ? flyout : this, message, L.Text("TrayTransferStatus"), MessageBoxButton.YesNo,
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
        // ANCHOR TRAY_STATE_ICON: failure before transfer; upload wins if both directions run.
        var running = view.Items.Where(x => x.Phase == TransferPhase.Active).Select(x => x.Direction).ToHashSet();
        bool failed = view.Error || HasMountFailure;
        TrayGlyph moving = IsMounting ? TrayGlyph.Dot
            : failed ? TrayGlyph.None
            : running.Contains(TransferDirection.Upload) ? TrayGlyph.Upload
            : running.Contains(TransferDirection.Download) ? TrayGlyph.Download
            : TrayGlyph.None;
        UpdateTrayBlink(moving != TrayGlyph.None);
        SetTrayIcon(GlyphIcon(moving != TrayGlyph.None ? (_blinkOn ? moving : TrayGlyph.None)
            : failed ? TrayGlyph.Cross
            : MountStates().Any(s => s == MountState.Connected) ? TrayGlyph.Check : TrayGlyph.None));
        if (_transferWindow is { } window && (window.IsVisible || includeHiddenWindow))
            window.UpdateStatus(view.Items, view.Available, view.Debug, summary, view.Total, DirectionLabel, view.Details, view.Controls);
        if (IsVisible && LiveTab.IsSelected)
        {
            if (_liveView is null)
                LiveScroll.Content = _liveView = new TransferStatusView(ChangeUploadExpiryAsync, ChangeTransferLimitAsync, RecoverTransferMountAsync, 25);
            _liveView.Update(view.Items, view.Available, view.Debug, summary, view.Total, DirectionLabel, view.Details, view.Controls);
        }
    }

    private void SetTrayIcon(Icon icon) { if (_tray is not null && !ReferenceEquals(_tray.Icon, icon)) _tray.Icon = icon; }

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

    private static Icon CloneIcon(Bitmap bitmap)
    {
        IntPtr handle = bitmap.GetHicon();
        try { using var borrowed = System.Drawing.Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    private void DisposeTray()
    {
        _transferPoll?.Stop();
        _statusFeed?.Dispose();
        _checkPipe?.Dispose();
        _transferWindow?.ClosePermanently(); _transferWindow = null;
        if (_tray is not null) { _tray.Visible = false; _tray.ContextMenuStrip?.Dispose(); _tray.Dispose(); _tray = null; }
        // The icons go last: hiding the tray icon still reads the one it shows.
        DisposeTrayState();
        _trayBaseIcon?.Dispose(); _trayBaseIcon = null;
    }
}
