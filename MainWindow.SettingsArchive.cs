using System.Text.Json;
using System.Windows;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR SETTINGS_UI: the persisted settings object is the source of truth for controls.
    private void LoadSettingsControls()
    {
        LoadStartupControls();
        DefaultCachePathBox.Text = _paths.ResolveCacheDirectory(_settings.DefaultCacheDirectory);
        RefreshCacheOverrides();
        BackupPathBox.Text = _paths.ResolveBackupDirectory(_settings.BackupDirectory);
        RefreshPreferenceChoices();
        RefreshAppUpdatePresentation();
    }

    private void LoadStartupControls()
    {
        AutostartBox.IsChecked = _settings.StartWithWindows;
        MinimizedBox.IsChecked = _settings.StartMinimized;
        CloseToTrayBox.IsChecked = _settings.CloseToTray;
    }

    private void RefreshPreferenceChoices()
    {
        _loadingSettingsControls = true;
        try
        {
            LanguageBox.ItemsSource = L.Choices();
            LanguageBox.SelectedValue = L.NormalizeSelection(_settings.Language);
            ThemeBox.ItemsSource = ThemePresentation.Choices();
            ThemeBox.SelectedValue = _settings.Theme;
            RefreshVisualThemeControls();
        }
        finally { _loadingSettingsControls = false; }
    }

    private void LanguageChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingSettingsControls || !_initialized || _vm.IsBusy || _store is null ||
            LanguageBox.SelectedValue is not string selection) return;
        string previous = _settings.Language;
        string next = L.NormalizeSelection(selection);
        if (previous == next) return;
        _settings.Language = next;
        try { _store.Save(_settings); }
        catch (Exception ex)
        {
            _settings.Language = previous;
            RefreshPreferenceChoices();
            AppDialogs.Show(this, ex.Message, L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        try
        {
            ApplyLanguage();
            _vm.Status = L.Text("SettingsSaved");
        }
        catch (Exception ex)
        {
            _vm.Status = ex.Message;
            AppDialogs.Show(this, ex.Message, L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ExportSettings_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_secrets is null || _store is null) return;
        ArchiveOptionsWindow options = new(true) { Owner = this };
        if (options.ShowDialog() != true) return;
        string? file = AppPathPicker.SaveFile(this, L.Text("ArchiveExport"), L.Text("ArchiveFilter"),
            _paths.BackupDirectory, $"rcloneWinLE-{DateTime.Now:yyyyMMdd-HHmmss}.zip", ".zip");
        if (file is null) return;
        var password = options.Password;
        bool include = options.IncludeCredentials;
        ct.ThrowIfCancellationRequested();
        await Task.Run(() =>
        {
            byte[]? config = null, key = null;
            try
            {
                if (include)
                {
                    // ANCHOR LIVE_EXPORT: read a single config snapshot; allow Rclone atomic replacement,
                    // but not concurrent in-place writers. Never modify the live configuration.
                    using (var stream = new FileStream(_paths.ConfigFile, FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete))
                    {
                        if (stream.Length > 8 * 1024 * 1024)
                            throw new InvalidDataException(L.Text("ArchiveInvalid"));
                        config = new byte[checked((int)stream.Length)];
                        stream.ReadExactly(config);
                    }
                    // DPAPI ciphertext is not portable; export the unwrapped key only inside AES ZIP.
                    key = JsonSerializer.SerializeToUtf8Bytes(_secrets.ReadPassword());
                    if (ConfigSecrets.IsEncrypted(config) && JsonSerializer.Deserialize<string>(key) is null)
                        throw new InvalidDataException(L.Text("ArchiveInvalidKey"));
                }
                using PortableSettings data = new(_settings, config, key,
                    ThemePresentation.Catalog(_paths).ReadImported(_settings.VisualThemeId));
                SettingsArchive.Write(file, data, password);
            }
            finally
            {
                if (config is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(config);
                if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            }
        }, ct);
        _vm.Status = L.Text("ArchiveExportDone");
    }, L.Text("ArchiveExporting"));

    private async void ImportSettings_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(async ct => { await ImportSettingsAsync(ct, firstRun: false); }, L.Text("ArchiveImporting"));

    // ANCHOR ARCHIVE_IMPORT_ENTRY: settings and first-run recovery share the same
    // ZIP reader, credential option, confirmation, transaction and rollback.
    private async Task<bool> ImportSettingsAsync(CancellationToken ct, bool firstRun)
    {
        if (_secrets is null || _store is null || !RequireDisconnected()) return false;
        string? file = AppPathPicker.OpenFile(this, L.Text("ArchiveImport"), L.Text("ArchiveFilter"));
        if (file is null) return false;
        ArchiveOptionsWindow options = new(false) { Owner = this };
        if (options.ShowDialog() != true) return false;
        string password = options.Password;
        using var data = await Task.Run(() => SettingsArchive.Read(file, password), ct);
        bool restore = options.IncludeCredentials && data.Config is not null;
        if (AppDialogs.Show(this, L.Text("ArchiveImportConfirm"), L.Text("ArchiveImport"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        ct.ThrowIfCancellationRequested();
        if (restore)
        {
            if (_remotes is null) return false;
            if (firstRun && !await EnsureRestoreEngineAsync(ct)) return false;
            _ = GetEngine();
        }
        bool refreshed = await ApplyArchiveAsync(data, restore, ct);
        // On first start the account list has not been loaded yet. A settings-only
        // archive may still be used with an already existing local configuration.
        if (firstRun && !restore && _engine?.HasEngine == true)
        {
            try { await RefreshRemotesAsync(CancellationToken.None); }
            catch (Exception) { refreshed = false; }
        }
        _vm.Status = L.Text(refreshed ? "ArchiveImportDone" : "ArchiveRefreshFailed");
        if (firstRun && !refreshed)
            AppDialogs.Show(this, _vm.Status, L.Text("ArchiveImport"), MessageBoxButton.OK, MessageBoxImage.Warning);
        if (firstRun && !restore && data.Settings.Mappings.Count > 0)
            AppDialogs.Show(this, L.Text("FirstRunNoCredentials"), L.Text("ArchiveImport"), MessageBoxButton.OK, MessageBoxImage.Information);
        return true; // The settings transaction committed, even if presentation refresh failed.
    }

    // ANCHOR SETTINGS_IMPORT_TRANSACTION: validate and back up before changing any live state.
    // On ordinary failures restore the exact old configuration/key pair, settings and autostart.
    private async Task<bool> ApplyArchiveAsync(PortableSettings data, bool restore, CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException(L.Text("ArchiveInvalid"));
        var secrets = _secrets ?? throw new InvalidOperationException(L.Text("ArchiveInvalid"));
        AppSettings previous = _settings;
        await PrepareCacheSettingsAsync(data.Settings, previous, ct, importing: true, replacingCredentials: restore);
        string backup = _paths.NewBackupDirectory("settings");
        string settingsBackupFile = Path.Combine(backup, "settings.json");
        bool previousSettingsExisted = File.Exists(_paths.SettingsFile);
        if (previousSettingsExisted) File.Copy(_paths.SettingsFile, settingsBackupFile);
        else new SettingsStore(settingsBackupFile).Save(previous);
        string? configBackup = restore ? secrets.CreateImportBackup() : null;
        string? stage = restore ? Path.Combine(_paths.ConfigDirectory, Guid.NewGuid().ToString("N") + ".conf") : null;
        bool configChanged = false, settingsChanged = false, registryChanged = false, cleanupFailed = false;
        string? importedThemeFile = null;
        string originalThemeId = data.Settings.VisualThemeId;
        try
        {
            if (restore && stage is not null && data.Config is not null && data.Key is not null && _remotes is not null)
            {
                string? key = JsonSerializer.Deserialize<string>(data.Key);
                await File.WriteAllBytesAsync(stage, data.Config, ct);
                // Existing config import performs private staging, Rclone validation, and atomic replacement.
                await _remotes.ImportAsync(stage, key, secrets.SavePassword, ct, allowNoSupportedProfiles: true);
                configChanged = true;
                await secrets.EncryptAsync(_runner, GetEngine(), ct);
            }
            ct.ThrowIfCancellationRequested();
            // A selected imported preset travels with its settings; never overwrite local presets.
            if (data.ThemePreset is not null)
            {
                var catalog = ThemePresentation.Catalog(_paths);
                byte[]? existing = null;
                try { existing = catalog.ReadImported(originalThemeId); }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { /* Preserve the invalid local file; import under a new ID. */ }
                if (existing is null || !existing.AsSpan().SequenceEqual(data.ThemePreset))
                {
                    var imported = catalog.ImportBytes(originalThemeId, data.ThemePreset);
                    importedThemeFile = Path.Combine(_paths.ThemeDirectory, imported.Id + ".json");
                    data.Settings.VisualThemeId = imported.Id;
                }
            }
            registryChanged = true;
            WindowsIntegration.SetAutostart(data.Settings.StartWithWindows);
            store.Save(data.Settings);
            settingsChanged = true;
            _settings = data.Settings;
            _paths.SetStorageDirectories(_settings);
        }
        catch (Exception original)
        {
            var errors = new List<Exception> { original };
            void Restore(Action action) { try { action(); } catch (Exception error) { errors.Add(error); } }
            if (configBackup is not null && (configChanged || stage is not null))
            {
                Restore(() => RestoreFile(Path.Combine(configBackup, "rclone.conf"), _paths.ConfigFile));
                Restore(() => RestoreFile(Path.Combine(configBackup, "password.dpapi"), _paths.SecretFile));
            }
            if (settingsChanged) Restore(() =>
            {
                if (previousSettingsExisted) File.Copy(settingsBackupFile, _paths.SettingsFile, overwrite: true);
                else if (File.Exists(_paths.SettingsFile)) File.Delete(_paths.SettingsFile);
            });
            if (registryChanged) Restore(() => WindowsIntegration.SetAutostart(previous.StartWithWindows));
            if (importedThemeFile is not null) Restore(() => File.Delete(importedThemeFile));
            data.Settings.VisualThemeId = originalThemeId;
            _settings = previous;
            _paths.SetStorageDirectories(previous);
            if (errors.Count > 1) throw new AggregateException(L.Text("ArchiveRollbackFailed"), errors);
            throw;
        }
        finally
        {
            if (stage is not null && File.Exists(stage))
            {
                try { File.Delete(stage); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { cleanupFailed = true; }
            }
        }
        // The transaction is already committed. Presentation failures must never roll back
        // the accompanying engine selection or misrepresent the persisted configuration.
        try
        {
            ThemePresentation.Apply(_settings.Theme);
            LoadSettingsControls();
            ApplyLanguage();
            if (restore && _remotes is not null) await RefreshRemotesAsync(CancellationToken.None);
            UpdateConfigProtection();
            return !cleanupFailed;
        }
        catch (Exception ex)
        {
            // Keep the committed state; refresh can be requested separately.
            _vm.Status = ex.Message;
            return false;
        }
    }

    private static void RestoreFile(string backup, string target)
    {
        if (File.Exists(backup)) File.Copy(backup, target, overwrite: true);
        else if (File.Exists(target)) File.Delete(target);
    }
}
