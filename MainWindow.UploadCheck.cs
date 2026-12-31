using RcloneWinLE.Core;
using RcloneWinLE.Services;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

public partial class MainWindow
{
    private UploadJournal? _journal;
    private bool _checkingUploads;

    private UploadJournal Journal => _journal ??= new UploadJournal(Path.Combine(_paths.SettingsDirectory, UploadJournal.FileName));

    // ANCHOR UPLOAD_CHECK: after every poll, note queued uploads and confirm finished ones at the remote.
    private async Task CheckUploadsAsync()
    {
        if (_mounts is not { } mounts) return;
        var drives = CurrentTransferSnapshots().Where(s => s.Snapshot?.RcAvailable == true)
            .Select(s => (s.Id, s.Start, Snapshot: s.Snapshot!, Mapping: _settings.Mappings.FirstOrDefault(m => m.Id == s.Id)))
            .Where(s => s.Mapping is { ReadOnly: false }).ToArray();
        foreach (var drive in drives) Journal.Observe(drive.Id, drive.Mapping!.RemoteSource, drive.Start, drive.Snapshot.Transfers);
        Journal.Save();
        if (_checkingUploads) return;
        _checkingUploads = true;
        List<string> missing = [];
        try
        {
            foreach (var drive in drives)
                foreach (var entry in Journal.Due(drive.Id, drive.Mapping!.RemoteSource, drive.Snapshot.Transfers, DateTimeOffset.UtcNow, 10))
                {
                    try
                    {
                        long? size = await mounts.RemoteSizeAsync(drive.Id, drive.Start, entry.Source, entry.Path);
                        string file = Path.Combine(drive.Mapping.MountPoint + "\\", entry.Path.Replace('/', '\\'));
                        bool onDrive = size is not null || await Task.Run(() => File.Exists(file));
                        if (Journal.Report(entry, size, onDrive, drive.Start, DateTimeOffset.UtcNow))
                            missing.Add(drive.Mapping.MountPoint + " " + entry.Path);
                    }
                    // Not reachable now: the entry stays and is looked up later.
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException
                        or System.Net.Http.HttpRequestException or System.Text.Json.JsonException) { break; }
                }
        }
        finally
        {
            _checkingUploads = false;
            Journal.Save();
        }
        if (missing.Count > 0)
            _tray?.ShowBalloonTip(10000, L.Text("Rclonewinle"), L.Text("UploadMissing", missing.Count, string.Join(", ", missing.Take(3))), Forms.ToolTipIcon.Warning);
    }

    private IReadOnlyList<StatusUpload> Unconfirmed(Guid mapping) =>
        Journal.For(mapping).Select(e => new StatusUpload(e.Path, e.Missing ? "missing" : "verify", null)).ToList();
}
