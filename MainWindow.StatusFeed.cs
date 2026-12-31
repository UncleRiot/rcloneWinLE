using System.Runtime.CompilerServices;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE;

public partial class MainWindow
{
    private StatusFeed? _statusFeed;
    private CheckPipe? _checkPipe;
    private readonly Dictionary<Guid, UploadLog> _uploadLogs = [];

    // ANCHOR STATUS_FEED_SOURCE: sent after every transfer poll, from the same data as the tray.
    private void PublishStatus()
    {
        var snapshots = CurrentTransferSnapshots();
        var drives = _settings.Mappings.Select(m =>
        {
            var state = _mounts?.GetStatus(m.Id).State ?? MountState.Disconnected;
            return StatusFeed.Drive(m.MountPoint, m.Name, state == MountState.Connected,
                state is MountState.Connecting or MountState.Reconnecting,
                state == MountState.Error || (_failedMounts.Contains(m.Id) && state != MountState.Connected),
                m.CacheMode, snapshots.FirstOrDefault(s => s.Id == m.Id).Snapshot, Unconfirmed(m.Id), Finished(m.Id),
                m.CacheMaxSizeGiB, m.CacheMaxSizeGiB > 0 ? null : FreeSpace(m.EffectiveCacheDirectory));
        }).ToArray();
        _statusFeed?.Publish(new(1, AppIdentity.CurrentVersion.ToString(), drives));
    }

    private static long? FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // ANCHOR CHECK_PIPE_SOURCE: settings and remote list are read on the UI thread.
    private async IAsyncEnumerable<CheckReply> CheckRemoteAsync(CheckRequest request, [EnumeratorCancellation] CancellationToken token)
    {
        var drive = await Dispatcher.InvokeAsync(() =>
        {
            var mapping = _settings.Mappings.FirstOrDefault(m => string.Equals(m.MountPoint, request.Mount, StringComparison.OrdinalIgnoreCase));
            var status = mapping is null ? null : _mounts?.GetStatus(mapping.Id);
            return status is { State: MountState.Connected, ProcessStartedAt: { } start }
                ? (Id: mapping!.Id, Start: start, Source: mapping.RemoteSource, Remotes: _remoteList.ToArray(), Mounts: _mounts) : default;
        });
        if (drive.Mounts is not { } mounts)
        {
            yield return new(Error: "notConnected");
            yield break;
        }
        foreach (string file in request.Files)
        {
            string path = request.Folder.Length == 0 ? file : request.Folder + "/" + file;
            yield return new(await RemoteCheck.FileAsync(
                (method, parameters, ct) => mounts.CheckCallAsync(drive.Id, drive.Start, method, parameters, ct),
                drive.Remotes, drive.Source, path, file, request.Download?.Contains(file) == true, TimeSpan.FromSeconds(1), token,
                request.Cache?.Contains(file) == true ? mounts.CompareAsync : null));
        }
    }

    private IReadOnlyList<StatusDone> Finished(Guid mapping)
    {
        if (!_uploadLogs.TryGetValue(mapping, out var log))
            _uploadLogs[mapping] = log = new(Path.Combine(_paths.LogDirectory, mapping.ToString("N") + ".log"));
        return log.Read();
    }
}
