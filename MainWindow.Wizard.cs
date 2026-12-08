using System.Windows;
using RcloneWinLE.Core;
using RcloneWinLE.Services;
using RcloneWinLE.Views;

namespace RcloneWinLE;

public partial class MainWindow
{
    private async void OpenWizard_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(ct => RunWizardAsync(ct, initial: !File.Exists(_paths.SettingsFile)), L.Text("WizardTitle"));

    // ANCHOR WIZARD_SESSION: no mount, engine or persisted setting is replaced until Save.
    private async Task RunWizardAsync(CancellationToken ct, bool initial)
    {
        if (_engine is null || _store is null || _secrets is null) return;
        var stage = new AppPaths(Path.Combine(_paths.ConfigDirectory, ".wizard-" + Guid.NewGuid().ToString("N")));
        bool committed = false;
        try
        {
            AppPaths.ProtectDirectory(stage.Root);
            stage.Initialize(migrate: false);
            // Read a consistent configuration snapshot without interfering with Rclone's atomic replace.
            using (var source = new FileStream(_paths.ConfigFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (source.Length > 8 * 1024 * 1024) throw new InvalidDataException(L.Text("ArchiveInvalid"));
                using var target = File.Create(stage.ConfigFile);
                await source.CopyToAsync(target, ct);
            }
            if (File.Exists(_paths.SecretFile)) File.Copy(_paths.SecretFile, stage.SecretFile);
            var wizard = new SetupWizardWindow(_paths, stage, _settings, new RcloneProcessRunner(stage.EngineLocations), _engine.ActivePath,
                initial, () => _mounts?.HasRunningMounts == true, CommitWizardAsync) { Owner = this };
            await wizard.InitializeAsync(ct);
            committed = wizard.ShowDialog() == true;
            if (!committed) _vm.Status = L.Text("WizardNoChangesSaved");
        }
        finally
        {
            // Theme and language previews are draft-only; discard restores both saved preferences.
            try { ThemePresentation.Apply(_settings.Theme); ApplyLanguage(); }
            finally
            {
                if (Directory.Exists(stage.Root))
                {
                    try { Directory.Delete(stage.Root, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _vm.Status = L.Text("WizardCleanupFailed", stage.Root);
                        AppDialogs.Show(this, _vm.Status, L.Text("WizardTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            }
        }
    }

    private async Task CommitWizardAsync(SetupWizardWindow wizard, CancellationToken ct)
    {
        if (_mounts?.HasRunningMounts == true) throw new InvalidOperationException(L.Text("DisconnectAllDrivesFirstEngineAndAccountConfiguration"));
        if (_engine is null) throw new InvalidOperationException(L.Text("SetUpAnRcloneEngineUnderAboutEngine"));
        _paths.BindCacheRoot(wizard.Draft);
        _paths.ValidateStorage(wizard.Draft);
        // Preserve existing cache identity and warn before removing or repointing a mapping.
        foreach (var before in _settings.Mappings.Where(m => m.CacheMode != VfsCacheMode.Off && Directory.Exists(m.EffectiveCacheDirectory)))
        {
            var after = wizard.Draft.Mappings.FirstOrDefault(m => m.Id == before.Id);
            bool changed = after is null || before.RemoteName != after.RemoteName || before.RemotePath != after.RemotePath ||
                !before.CacheDirectory.Equals(after.CacheDirectory, StringComparison.OrdinalIgnoreCase) || before.CacheMode != after.CacheMode;
            if (changed && AppDialogs.Show(wizard, L.Text("ACacheAlreadyExistsForThisDriveChanging"), L.Text("ConsiderExistingCache"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                throw new OperationCanceledException(L.Text("OperationCanceled"));
        }
        using var data = wizard.CreateCommitData();
        _paths.SetStorageDirectories(data.Settings);
        bool refreshed;
        try
        {
            // Reuse the ZIP import transaction for settings, config/key, backups, registry and rollback.
            if (wizard.CandidateEngine is { } candidate)
                refreshed = await _engine.ImportWithConfigurationAsync(candidate,
                    () => ApplyArchiveAsync(data, wizard.CredentialsChanged, ct), EngineProgress(), ct);
            else refreshed = await ApplyArchiveAsync(data, wizard.CredentialsChanged, ct);
        }
        catch
        {
            _paths.SetStorageDirectories(_settings);
            throw;
        }
        // A display refresh happens after commit and must not report a successful rollback.
        try
        {
            await RefreshAboutAsync(CancellationToken.None);
            await RefreshRemotesAsync(CancellationToken.None);
            _vm.Status = L.Text(refreshed ? "WizardSaved" : "ArchiveRefreshFailed");
        }
        catch (Exception) { _vm.Status = L.Text("ArchiveRefreshFailed"); }
    }
}
