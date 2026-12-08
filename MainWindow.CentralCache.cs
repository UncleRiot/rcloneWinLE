using System.Diagnostics;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE;

public partial class MainWindow
{
    private void RefreshCacheOverrides()
    {
        if (CacheOverridesText is null) return;
        var sessions = CurrentTransferSnapshots();
        string[] lines = _settings.Mappings.Select(mapping =>
        {
            string summary = L.Text("CacheDriveSummary", mapping.MountPoint, mapping.Name,
                L.Text(mapping.CacheMode.ToString()), mapping.CacheMaxSizeGiB, mapping.CacheMaxAgeHours);
            if (!string.IsNullOrWhiteSpace(mapping.LegacyCacheDirectory)) summary += Environment.NewLine + L.Text("CacheRecoveryPath", mapping.EffectiveCacheDirectory);
            if (mapping.CacheMode != VfsCacheMode.Off && sessions.Any(s => s.Id == mapping.Id))
            {
                var snapshot = sessions.First(s => s.Id == mapping.Id).Snapshot;
                summary += Environment.NewLine + L.Text(snapshot?.CachePathVerified switch { true => "TrayCachePathVerified", false => "TrayCachePathMismatch", _ => "TrayCachePathUnknown" });
                if (!string.IsNullOrWhiteSpace(snapshot?.CachePath)) summary += ": " + snapshot.CachePath;
            }
            return summary;
        }).ToArray();
        string text = lines.Length == 0 ? "" : L.Text("CacheDriveOverrides") + Environment.NewLine + string.Join(Environment.NewLine, lines);
        if (CacheOverridesText.Text != text) CacheOverridesText.Text = text;
    }

    private async Task MigrateLegacyCacheAtStartupAsync(CancellationToken ct)
    {
        if (_store is null || !_settings.Mappings.Any(m => !string.IsNullOrWhiteSpace(m.LegacyCacheDirectory))) return;
        var next = SettingsStore.Deserialize(SettingsStore.Serialize(_settings));
        try { await PrepareCacheSettingsAsync(next, _settings, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException) { return; }
        if (next.Mappings.Zip(_settings.Mappings).Any(pair => pair.First.LegacyCacheDirectory != pair.Second.LegacyCacheDirectory))
        {
            _store.Save(next);
            _settings = next;
            _paths.SetStorageDirectories(next);
        }
    }

    // ANCHOR CENTRAL_CACHE_COMMIT: settings are published only after checking all old
    // caches. Recovery paths are retained for pending/unknown legacy data. An explicit
    // central root change must be all-or-nothing; no existing cache is deleted.
    private async Task PrepareCacheSettingsAsync(AppSettings next, AppSettings previous, CancellationToken ct, bool importing = false, bool replacingCredentials = false)
    {
        _paths.BindCacheRoot(previous);
        _paths.BindCacheRoot(next);
        _paths.ValidateStorage(next);
        string root = _paths.ResolveCacheDirectory(next.DefaultCacheDirectory);
        bool rootChanged = !CentralCacheMigration.SamePath(root, _paths.ResolveCacheDirectory(previous.DefaultCacheDirectory));
        bool active = _mounts?.HasRunningMounts == true;
        if (active && (rootChanged || importing)) throw new InvalidOperationException(L.Text("CacheMigrationDisconnect"));
        await Task.Run(() =>
        {
            // Conservatively do not relocate while an external rclone process is running.
            bool busy = active;
            if (!busy)
            {
                var processes = Process.GetProcessesByName("rclone");
                try { busy = processes.Length > 0; }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            if (rootChanged && busy) throw new InvalidOperationException(L.Text("CacheMigrationDisconnect"));
            if (importing)
            {
                foreach (var before in previous.Mappings)
                {
                    var after = next.Mappings.FirstOrDefault(m => m.Id == before.Id);
                    if (replacingCredentials || after is null || after.RemoteSource != before.RemoteSource || (before.CacheMode != VfsCacheMode.Off && after.CacheMode == VfsCacheMode.Off))
                    {
                        if (busy || !CentralCacheMigration.IsClean(before.EffectiveCacheDirectory))
                            throw new IOException(L.Text("CacheMigrationPending", before.EffectiveCacheDirectory));
                    }
                }
            }
            foreach (var mapping in next.Mappings)
            {
                ct.ThrowIfCancellationRequested();
                var before = previous.Mappings.FirstOrDefault(m => m.Id == mapping.Id && m.RemoteSource == mapping.RemoteSource);
                string sourceBase = before?.CacheDirectory ?? mapping.CacheDirectory;
                if (string.IsNullOrWhiteSpace(sourceBase)) sourceBase = root;
                string source = Path.Combine(sourceBase, mapping.Id.ToString("N"));
                string destination = Path.Combine(root, mapping.Id.ToString("N"));
                if (importing && before is not null && !string.IsNullOrWhiteSpace(mapping.LegacyCacheDirectory) &&
                    !CentralCacheMigration.SamePath(mapping.LegacyCacheDirectory, sourceBase) &&
                    CentralCacheMigration.ContainsData(mapping.EffectiveCacheDirectory))
                    throw new IOException(L.Text("CacheMigrationConflict", mapping.EffectiveCacheDirectory));
                if (CentralCacheMigration.SamePath(source, destination))
                {
                    mapping.LegacyCacheDirectory = null;
                    continue;
                }
                try
                {
                    if (busy) throw new IOException(L.Text("CacheMigrationDisconnect"));
                    if (!CentralCacheMigration.IsClean(source)) throw new IOException(L.Text("CacheMigrationPending", source));
                    CentralCacheMigration.CopyCleanCache(source, destination, AppPaths.ProtectDirectory, ct);
                    mapping.LegacyCacheDirectory = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
                {
                    if (rootChanged) throw new IOException(L.Text("CacheMigrationPending", source), ex);
                    // Keep the exact old location so rclone can resume writeback. The central
                    // page names this exception; Save retries after the drive is disconnected.
                    mapping.LegacyCacheDirectory = sourceBase;
                }
            }
        }, ct);
    }
}
