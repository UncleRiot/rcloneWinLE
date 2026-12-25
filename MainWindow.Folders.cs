using System.Windows;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR SETTINGS_FOLDERS: the data folder takes effect on the next start, so it is changed
    // by its own confirmed action instead of the apply bar.
    private void LoadDataFolderControls()
    {
        DataFolderBox.Text = _paths.Root;
    }

    private async void CacheSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _vm.IsBusy) return;
        var next = SettingsStore.Clone(_settings);
        if (!CacheSettingsWindow.Edit(this, next)) return;
        await RunAsync(ct =>
        {
            next.BindCachePolicy();
            PersistSettings(next);
            RebuildRows();
            _vm.Status = L.Text("SettingsSaved");
            return Task.CompletedTask;
        }, L.Text("SavingSettings"));
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(Path.Combine(_paths.Root, (string)((FrameworkElement)sender).Tag));
    private void OpenCacheFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_paths.CacheDirectory);
    private void OpenBackupFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_paths.BackupDirectory);

    private async void ChangeDataFolder_Click(object sender, RoutedEventArgs e)
    {
        string? folder = AppPathPicker.PickFolder(this, L.Text("DataFolder"), _paths.Root);
        if (folder is not null) await MoveDataFolderAsync(folder);
    }


    private async Task MoveDataFolderAsync(string folder)
    {
        if (!_initialized || _vm.IsBusy) return;
        bool moved = false, copied = false;
        string source = _paths.Root;
        string[] keep = [_paths.CacheDirectory, _paths.BackupDirectory];
        await RunAsync(async ct =>
        {
            string target = Path.GetFullPath(folder);
            if (CentralCacheMigration.SamePath(target, _paths.Root) || !RequireDisconnected()) return;
            if (DraftAreas().Count > 0) throw new InvalidOperationException(L.Text("DataFolderDrafts"));
            if (_settings.Mappings.Any(m => target.StartsWith(m.MountPoint, StringComparison.OrdinalIgnoreCase)) ||
                DataRootArgument.DataFolders.Any(name => CentralCacheMigration.IsInside(target, Path.Combine(_paths.Root, name))))
                throw new InvalidOperationException(L.Text("DataFolderInvalidTarget"));
            if (DataRootArgument.HasData(target))
            {
                new SettingsStore(Path.Combine(target, "Settings", "settings.json")).Load();
                if (!Ask(L.Text("DataFolderAdopt", target))) return;
            }
            else
            {
                if (!DataRootArgument.IsFree(target)) throw new InvalidOperationException(L.Text("DataFolderNotEmpty", target));
                // Cache and backups stay where they are: pending uploads must remain reachable.
                var next = new AppPaths(target);
                var moving = SettingsStore.Clone(_settings);
                if (moving.DefaultCacheDirectory.Length > 0 || Directory.Exists(_paths.CacheDirectory))
                    moving.DefaultCacheDirectory = AppPaths.NormalizeSelection(_paths.CacheDirectory, next.DefaultCacheDirectory);
                if (moving.BackupDirectory.Length > 0 || Directory.Exists(_paths.BackupDirectory))
                    moving.BackupDirectory = AppPaths.NormalizeSelection(_paths.BackupDirectory, next.DefaultBackupDirectory);
                next.ValidateStorage(moving);
                if (!Ask(L.Text("DataFolderCopy", target))) return;
                await Task.Run(() => DataRootArgument.Copy(_paths.Root, target, AppPaths.ProtectDirectory), ct);
                new SettingsStore(next.SettingsFile).Save(moving);
                copied = true;
            }
            DataRootArgument.WritePointer(AppPaths.PointerDirectory, target);
            moved = true;
        }, L.Text("SavingSettings"));
        if (!moved) return;
        // The running instance still works on the old folder; it must not write there any more.
        if (copied)
            try { DataRootArgument.RemoveData(source, keep); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppDialogs.Show(this, L.Text("DataFolderCleanupFailed", source, ex.Message), L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Warning); }
        AppDialogs.Show(this, L.Text("DataFolderDone"), L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Information);
        await ExitAsync();
    }

    // ANCHOR IMPORT_PATHS: a backup from another system may name drives that do not exist here.
    private bool ResolveImportedPaths(AppSettings settings)
    {
        static bool Missing(string? path) => !string.IsNullOrWhiteSpace(path) &&
            Path.GetPathRoot(path) is { Length: > 0 } root && !Directory.Exists(root);
        string? Choose(string path, string label)
        {
            if (!Missing(path)) return path;
            var answer = AppDialogs.Show(this, L.Text("ImportPathUnavailable", L.Text(label), path), L.Text("ArchiveImport"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            return answer switch
            {
                MessageBoxResult.Yes => AppPathPicker.PickFolder(this, L.Text(label), ""),
                MessageBoxResult.No => "",
                _ => null
            };
        }
        if (Choose(settings.DefaultCacheDirectory, "WizardDefaultCache") is not { } cache) return false;
        settings.DefaultCacheDirectory = cache;
        if (Choose(settings.BackupDirectory, "WizardBackupFolder") is not { } backup) return false;
        settings.BackupDirectory = backup;
        foreach (var mapping in settings.Mappings)
            if (Missing(mapping.LegacyCacheDirectory)) mapping.LegacyCacheDirectory = null;
        return true;
    }

    // The cache is not part of a backup, so pending uploads are pointed out before creating one.
    private bool HasPendingUploads() => _settings.Mappings.Any(mapping =>
    {
        try { return !CentralCacheMigration.IsClean(Path.Combine(mapping.EffectiveCacheDirectory, mapping.Id.ToString("N"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { return true; }
    });
}
