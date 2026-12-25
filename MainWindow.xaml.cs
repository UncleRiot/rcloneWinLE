using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using RcloneWinLE.Core;
using RcloneWinLE.Services;
using RcloneWinLE.ViewModels;
using RcloneWinLE.Views;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly AppPaths _paths = new();
    private readonly IRcloneRunner _runner;
    private readonly bool _autostart;
    private SettingsStore? _store;
    private AppSettings _settings = new();
    private ConfigSecrets? _secrets;
    private EngineManager? _engine;
    private RemoteConfigurationService? _remotes;
    private MountService? _mounts;
    private Forms.NotifyIcon? _tray;
    private CancellationTokenSource? _operation;
    private bool _initialized;
    private bool _loadingSettingsControls;
    private EngineUpdateInfo? _lastUpdate;
    private bool _exiting;
    private IReadOnlyList<RemoteInfo> _remoteList = [];

    public MainWindow(bool autostart)
    {
        _autostart = autostart;
        _runner = new RcloneProcessRunner(_paths.EngineLocations);
        InitializeComponent(); DataContext = _vm;
        Title = AppIdentity.WindowTitle;
        InitializeVisualThemes();
    }

    internal async Task InitializeAsync()
    {
        if (_initialized) return;
        await RunAsync(async ct =>
        {
            _paths.Initialize();
            _store = new SettingsStore(_paths.SettingsFile, _paths.LatestSettingsBackupDirectory);
            bool firstRun = !File.Exists(_paths.SettingsFile);
            _settings = _store.Load();
            _paths.SetStorageDirectories(_settings);
            L.Select(_settings.Language);
            if (AppPaths.ForeignData) _paths.BackupBeforeForeignAccess();
            await MigrateLegacyCacheAtStartupAsync(ct);
            ThemePresentation.Apply(_settings.Theme);
            RefreshVisualThemeControls();
            // ANCHOR STARTUP_VISIBILITY: initialize without ever showing a tray-only window.
            if (!_settings.StartMinimized) Show();
            _secrets = new ConfigSecrets(_paths);
            SetupTray();
            _engine = new EngineManager(_paths.EngineDirectory, _runner, () => _mounts?.HasRunningMounts == true);
            await _engine.LoadAsync(ct);
            _remotes = new RemoteConfigurationService(_runner, GetEngine, _paths.ConfigFile, _secrets.EnvironmentForConfig, keepInternalBackup: false);
            _mounts = new MountService(_runner, GetEngine, _paths.ConfigFile, _secrets.EnvironmentForConfig, _paths.LogDirectory,
                () => _engine.IsChangingEngine);
            _mounts.StatusChanged += MountStatusChanged;
            System.Windows.Application.Current.SessionEnding += Windows_SessionEnding;
            LoadSettingsControls();
            _initialized = true;
            RebuildRows();
            // Keep the repair/import/About UI usable if engine or credential checks fail.
            if (_engine.HasEngine) Tabs.SelectedItem = DrivesTab; else ShowComponents();
            string bundled = Path.Combine(AppContext.BaseDirectory, "Engine", "rclone.exe");
            bool runInitialWizard = firstRun && !_settings.StartMinimized && !_autostart;
            if (!runInitialWizard && !_engine.HasEngine && File.Exists(bundled))
                await _engine.ImportAsync(bundled, progress: EngineProgress(), cancellationToken: ct);
            if (_engine.HasEngine && !runInitialWizard)
            {
                await RefreshRemotesAsync(ct);
                // First-use data already lives in the private directory; encrypt it with rclone itself.
                if (!_secrets.IsEncrypted()) await _secrets.EncryptAsync(_runner, GetEngine(), ct);
            }
            // ANCHOR FIRST_START: offer recovery before requiring a configured engine or account.
            bool restored = false;
            if (runInitialWizard)
            {
                restored = await RunFirstStartAsync(ct);
                // A new setup or a cancelled chooser must still leave the ordinary UI usable.
                if (!restored && _engine.HasEngine) await RefreshRemotesAsync(ct);
            }
            await RefreshAboutAsync(ct);
            RebuildRows();
            if (restored)
            {
                if (!_engine.HasEngine || WindowsIntegration.FindWinFspVersion() is null)
                {
                    ShowComponents();
                    _vm.Status = L.Text(!_engine.HasEngine ? "DownloadOrImportAnRcloneEngine" : "WizardWinFspMissing");
                    AppDialogs.Show(this, _vm.Status, L.Text("FirstRunRestore"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                Tabs.SelectedItem = DrivesTab;
                if (_settings.StartMinimized) Hide();
            }
            List<string> startupErrors = [];
            if (_engine.HasEngine)
                {
                NotifyMounting(_settings.Mappings.Where(x => x.AutoConnect));
                foreach (DriveMapping mapping in _settings.Mappings.Where(x => x.AutoConnect))
                    try { ValidateMapping(mapping); await _mounts.ConnectAsync(mapping, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { _failedMounts.Add(mapping.Id); startupErrors.Add($"{mapping.MountPoint}: {ex.Message}"); }
                    }
            if (!_engine.HasEngine) { ShowComponents(); _vm.Status = L.Text("DownloadOrImportAnRcloneEngine"); }
            else _vm.Status = startupErrors.Count == 0 ? L.Text("ReadySelectOrAddADrive") : string.Join(" | ", startupErrors);
            if (!firstRun && !restored) CountStartForBackupReminder();
            if (!firstRun && !restored && !_autostart) OfferAutostartCorrection();
        }, L.Text("StartingRclonewinle"));
        NotifyBackupReminderIfVisible();
        if (_initialized && !_exiting && _settings.AutoCheckForUpdates)
            await CheckAppUpdateAsync(automatic: true, notify: true);
        if (!_initialized)
        {
            DisposeTray();
            _exiting = true;
            System.Windows.Application.Current.Shutdown(1);
        }
    }

    // ANCHOR AUTOSTART_TARGET: after the app was copied elsewhere, offer to move the entry along.
    private void OfferAutostartCorrection()
    {
        if (_store is null || !_settings.StartWithWindows || WindowsIntegration.IsDevelopmentCopy ||
            Environment.ProcessPath is not { } executable) return;
        string? current = WindowsIntegration.ReadAutostart();
        if (string.Equals(current, AutostartEntry.Command(executable), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(_settings.AutostartDeclinedPath, executable, StringComparison.OrdinalIgnoreCase)) return;
        string message = L.Text("AutostartCorrect", current ?? L.Text("AutostartMissing"), executable);
        MessageBoxResult answer = IsVisible
            ? AppDialogs.Show(this, message, L.Text("Rclonewinle"), MessageBoxButton.YesNo, MessageBoxImage.Question)
            : AppDialogs.Show(message, L.Text("Rclonewinle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) WindowsIntegration.SetAutostart(true);
        else { _settings.AutostartDeclinedPath = executable; _store.Save(_settings); }
    }

    // ANCHOR MAIN_NAVIGATION: repair navigation uses named sections, not tab positions.
    private void ShowComponents()
    {
        Tabs.SelectedItem = SettingsTab;
        SettingsSections.SelectedItem = ComponentsTab;
    }

    private string GetEngine() => _engine?.ActivePath ?? throw new InvalidOperationException(L.Text("SetUpAnRcloneEngineUnderAboutEngine"));

    private async Task RunAsync(Func<CancellationToken, Task> action, string status)
    {
        if (_vm.IsBusy) return;
        _vm.IsBusy = true; _vm.Status = status;
        using CancellationTokenSource operation = new(); _operation = operation;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { _vm.Status = L.Text("OperationCanceled"); }
        catch (Exception ex)
        {
            _vm.Status = ex.Message;
            if (IsVisible) AppDialogs.Show(this, ex.Message, L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Error);
            else AppDialogs.Show(ex.Message, L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            // A cancelled dialog must not leave its progress text behind.
            if (_vm.Status == status) _vm.Status = L.Text("ReadySelectOrAddADrive");
            _operation = null; _vm.IsBusy = false;
        }
    }

    private IProgress<EngineProgress> EngineProgress() => new Progress<EngineProgress>(p => _vm.Status = p.Message);

    private async Task RefreshRemotesAsync(CancellationToken ct)
    {
        if (_remotes is null) return;
        _remoteList = await _remotes.GetRemotesAsync(ct);
        string? prior = (RemotesGrid.SelectedItem as RemoteInfo)?.Name;
        ShowAccounts(prior);
        RebuildRows(); UpdateConfigProtection();
    }

    private readonly HashSet<string> _expiredAccounts = new(StringComparer.Ordinal);

    private void ShowAccounts(string? selected)
    {
        _vm.Remotes.Clear();
        foreach (RemoteInfo remote in _remoteList.Where(x => MappingValidation.IsOneDrive(x, _remoteList)))
            _vm.Remotes.Add(remote with { SignInExpired = _expiredAccounts.Contains(remote.Name) });
        RemotesGrid.SelectedItem = _vm.Remotes.FirstOrDefault(x => x.Name == selected) ?? _vm.Remotes.FirstOrDefault();
    }

    // The sign-in belongs to the OneDrive profile, also when the drive goes through a crypt profile.
    private void TrackSignIn(MountStatus status)
    {
        if (!status.SignInExpired && status.State != MountState.Connected) return;
        string? name = _settings.Mappings.FirstOrDefault(x => x.Id == status.MappingId)?.RemoteName;
        RemoteInfo? remote = _remoteList.FirstOrDefault(x => x.Name == name);
        if (remote?.IsCrypt == true) name = remote.Target?.Split(':')[0];
        if (name is null) return;
        if (status.SignInExpired ? _expiredAccounts.Add(name) : _expiredAccounts.Remove(name))
            ShowAccounts((RemotesGrid.SelectedItem as RemoteInfo)?.Name);
    }


    private void UpdateConfigProtection()
    {
        bool encrypted = _secrets?.IsEncrypted() == true;
        _vm.ConfigUnprotected = _secrets is not null && !encrypted;
        _vm.ConfigProtection = L.Text(encrypted ? "AccountsEncrypted" : "AccountsNotEncrypted");
    }

    // ANCHOR COMPONENT_ACTIONS: a button is only offered when there is something to do.
    private void RefreshComponentButtons()
    {
        static System.Windows.Visibility Show(bool show) => show ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        EngineUpdateButton.Visibility = Show(_engine?.HasEngine == true && _lastUpdate?.UpdateAvailable == true);
        EngineDownloadButton.Visibility = Show(_engine?.HasEngine != true);
        WinFspDownloadButton.Visibility = Show(WindowsIntegration.FindWinFspVersion() is null);
    }

    private async Task RefreshAboutAsync(CancellationToken ct)
    {
        _vm.WinFsp = WindowsIntegration.WinFspVersion();
        if (_engine?.HasEngine == true)
        {
            EngineInfo info = await _engine.GetActiveInfoAsync(ct);
            _vm.EngineVersion = "v" + info.Version; _vm.EnginePath = info.Path; _vm.EngineHash = info.Sha256;
        }
        UpdateConfigProtection();
        RefreshComponentButtons();
    }

    private void RebuildRows()
    {
        Guid? selected = (MappingGrid.SelectedItem as MappingRow)?.Mapping.Id;
        _vm.Mappings.Clear();
        foreach (DriveMapping mapping in _settings.Mappings)
        {
            MappingRow row = new(mapping, _remoteList);
            if (_mounts is not null) row.Update(_mounts.GetStatus(mapping.Id));
            _vm.Mappings.Add(row);
        }
        MappingGrid.SelectedItem = _vm.Mappings.FirstOrDefault(x => x.Mapping.Id == selected) ?? _vm.Mappings.FirstOrDefault();
        _vm.RefreshDriveSummary();
        RefreshCacheRecovery();
        UpdateTrayText();
    }

    private void MountStatusChanged(object? sender, MountStatus status)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            _vm.Mappings.FirstOrDefault(x => x.Mapping.Id == status.MappingId)?.Update(status);
            TrackSignIn(status);
            _vm.RefreshDriveSummary();
            if (status.State == MountState.Connected) _failedMounts.Remove(status.MappingId);
            UpdateTrayText();
        });
    }

    private void ValidateMapping(DriveMapping mapping)
    {
        var errors = MappingValidation.Validate(mapping, _settings.Mappings, _remoteList);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        if (WindowsIntegration.FindWinFspVersion() is null) throw new InvalidOperationException(L.Text("WinfspWasNotFoundInstallItUsingThe"));
    }

    private bool RequireDisconnected()
    {
        if (_mounts?.HasRunningMounts != true) return true;
        AppDialogs.Show(this, L.Text("DisconnectAllDrivesFirstEngineAndAccountConfiguration"), L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private bool RequireInactive(DriveMapping mapping)
    {
        MountStatus? status = _mounts?.GetStatus(mapping.Id);
        if (MappingRow.CanModify(status)) return true;
        AppDialogs.Show(this, L.Text("DisconnectThisDriveBeforeEditingOrRemovingIt"), L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void SaveMappings(List<DriveMapping> mappings)
    {
        var previous = _settings.Mappings;
        _settings.Mappings = mappings;
        _paths.BindCacheRoot(_settings);
        try { _store?.Save(_settings); }
        catch { _settings.Mappings = previous; throw; }
        RebuildRows();
    }

    private async void AddMapping_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_remotes is null) return;
        await RefreshRemotesAsync(ct);
        if (!_remoteList.Any(x => MappingValidation.IsOneDrive(x, _remoteList)))
        { Tabs.SelectedItem = AccountsTab; _vm.Status = L.Text("SignInToOnedriveOrImportAnExisting"); return; }
        string letter = DriveLetters.FirstFree(_settings.Mappings);
        DriveMapping mapping = new() { CentralCacheDirectory = _paths.ResolveCacheDirectory(_settings.DefaultCacheDirectory), DriveLetter = letter, RemoteName = _remoteList.First(x => MappingValidation.IsOneDrive(x, _remoteList)).Name };
        _settings.ApplyCachePolicy(mapping);
        MappingEditorWindow dialog = new(mapping, _settings.Mappings, _remoteList, _remotes) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } result) { SaveMappings([.. _settings.Mappings, result]); _vm.Status = L.Text("DriveSaved"); }
    }, L.Text("AddingDrive"));

    private async void EditMapping_Click(object sender, RoutedEventArgs e)
    {
        if (MappingFromAction(sender) is not MappingRow row) return;
        await RunAsync(async ct =>
        {
            if (_remotes is null) return;
            bool viewOnly = !MappingRow.CanModify(_mounts?.GetStatus(row.Mapping.Id));
            if (!viewOnly) await RefreshRemotesAsync(ct);
            MappingEditorWindow dialog = new(row.Mapping, _settings.Mappings, _remoteList, _remotes, viewOnly) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is { } result)
            {
                if (!RequireInactive(row.Mapping)) return;
                DriveMapping before = row.Mapping;
                bool changesCacheIdentity = before.RemoteName != result.RemoteName || before.RemotePath != result.RemotePath ||
                    !before.CacheDirectory.Equals(result.CacheDirectory, StringComparison.OrdinalIgnoreCase) || before.CacheMode != result.CacheMode;
                if (changesCacheIdentity && before.CacheMode != VfsCacheMode.Off && Directory.Exists(before.EffectiveCacheDirectory))
                {
                    if (AppDialogs.Show(this,
                        L.Text("ACacheAlreadyExistsForThisDriveChanging"),
                        L.Text("ConsiderExistingCache"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    // Keep the exact previous mapping available even after later settings saves overwrite .bak.
                    string history = _paths.NewBackupDirectory("mapping");
                    var recovery = before.Copy(); recovery.LegacyCacheDirectory = before.CacheDirectory;
                    File.WriteAllText(Path.Combine(history, before.Id.ToString("N") + "-" + Guid.NewGuid().ToString("N") + ".json"),
                        System.Text.Json.JsonSerializer.Serialize(recovery, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                }
                SaveMappings(_settings.Mappings.Select(x => x.Id == result.Id ? result : x).ToList()); _vm.Status = L.Text("DriveSaved");
            }
        }, L.Text("EditingDrive"));
    }

    private async void RemoveMapping_Click(object sender, RoutedEventArgs e)
    {
        if (MappingFromAction(sender) is not MappingRow row) return;
        await RunAsync(_ =>
        {
            if (!RequireInactive(row.Mapping)) return Task.CompletedTask;
            if (AppDialogs.Show(this, L.Text("RemoveMappingNNcloudFilesAndAnyExisting", row.Letter, row.Name), L.Text("RemoveDrive"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            { SaveMappings(_settings.Mappings.Where(x => x.Id != row.Mapping.Id).ToList()); _vm.Status = L.Text("MappingRemovedDataRetained"); }
            return Task.CompletedTask;
        }, L.Text("RemovingMapping"));
    }

    // ANCHOR DRIVE_ROW_ACTIONS: detached context menus and row buttons carry the actual mapping.
    private static MappingRow? MappingFromAction(object sender) =>
        (sender as FrameworkElement)?.DataContext as MappingRow;

    private void OpenActions_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || sender is not System.Windows.Controls.Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private async void ToggleDrive_Click(object sender, RoutedEventArgs e)
    {
        if (MappingFromAction(sender) is not MappingRow row || _mounts is null || _vm.IsBusy) return;
        var state = _mounts.GetStatus(row.Mapping.Id);
        // A background reconnect may change the state before the click is dispatched.
        // Do not perform the opposite of the action the user actually saw.
        if (state.State == MountState.Disconnecting || MappingRow.RequiresDisconnect(state) != row.NeedsDisconnect)
        {
            row.Update(state);
            _vm.RefreshDriveSummary();
            UpdateTrayText();
            return;
        }
        if (MappingRow.RequiresDisconnect(state))
            await RunAsync(async ct =>
            {
                string warning = row.Mapping.ReadOnly ? L.Text("CloseOpenFilesAndFinishTransfersBeforeDisconnecting") : _mounts.GetDisconnectWarning(row.Mapping.Id);
                if (!ConfirmDisconnect(await WithPendingUploadsAsync(warning, row.Mapping.Id))) return;
                await _mounts.DisconnectAsync(row.Mapping.Id, ct); _vm.Status = L.Text("DriveDisconnected");
            }, L.Text("DisconnectingDrive"));
        else
            await RunAsync(async ct =>
            {
                NotifyMounting([row.Mapping]);
                try { ValidateMapping(row.Mapping); await _mounts.ConnectAsync(row.Mapping, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _failedMounts.Add(row.Mapping.Id); RefreshTransferTray(); throw; }
                _vm.Status = L.Text("ConnectionStatusRefreshed");
            }, L.Text("ConnectingDrive"));
    }

    private async void ConnectAll_Click(object sender, RoutedEventArgs e) => await RunAsync(ConnectAllAsync, L.Text("ConnectingDrives"));
    private async Task ConnectAllAsync(CancellationToken ct)
    {
        if (_mounts is null) return;
        List<string> errors = [];
        NotifyMounting(_settings.Mappings);
        foreach (DriveMapping mapping in _settings.Mappings)
        {
            try { ValidateMapping(mapping); await _mounts.ConnectAsync(mapping, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _failedMounts.Add(mapping.Id); errors.Add(mapping.MountPoint + " " + ex.Message); }
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        _vm.Status = L.Text("AllConfiguredDrivesConnected");
    }

    private async void DisconnectAll_Click(object sender, RoutedEventArgs e) => await RunAsync(DisconnectAllAsync, L.Text("DisconnectingDrives"));
    private async Task DisconnectAllAsync(CancellationToken ct)
    {
        if (_mounts is null || !ConfirmDisconnect(await WithPendingUploadsAsync(L.Text("CloseOpenFilesAndFinishTransfersBeforeDisconnecting")))) return;
        await _mounts.DisconnectAllAsync(ct); _vm.Status = L.Text("AllDrivesDisconnected");
    }

    private bool ConfirmDisconnect(string? message = null) => AppDialogs.Show(this,
        message ?? L.Text("CloseOpenFilesAndFinishTransfersBeforeDisconnecting"),
        L.Text("DisconnectDrives"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private async void Probe_Click(object sender, RoutedEventArgs e)
    {
        if (MappingFromAction(sender) is not MappingRow row) return;
        await RunAsync(async ct =>
        {
            if (_remotes is null) return;
            await _remotes.ProbeFolderAsync(row.Mapping.RemoteName, row.Mapping.RemotePath, ct);
            _vm.Status = L.Text("CloudFolderForIsReachableNotAnUpload", row.Letter);
        }, L.Text("CheckingCloudFolder"));
    }

    private void OpenDrive_Click(object sender, RoutedEventArgs e) => OpenMapping(MappingFromAction(sender));

    private void OpenMapping(MappingRow? row)
    {
        if (row is null || _vm.IsBusy) return;
        if (_mounts?.GetStatus(row.Mapping.Id).State != MountState.Connected) { _vm.Status = L.Text("ConnectTheDriveFirst"); return; }
        try { WindowsIntegration.OpenDirectory(row.Letter + "\\"); } catch (Exception ex) { _vm.Status = ex.Message; }
    }

    private void MappingGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        OpenMapping(MappingFromAction(sender));
        e.Handled = true;
    }

    private void MappingGrid_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not (System.Windows.Controls.ListBoxItem or System.Windows.Controls.ListBox)) return;
        OpenMapping(MappingGrid.SelectedItem as MappingRow);
        e.Handled = true;
    }

    private async void NewOneDrive_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        _ = GetEngine(); if (_remotes is null || !RequireDisconnected()) return;
        RemoteSetupWindow dialog = new(_remotes) { Owner = this };
        dialog.ShowDialog(); await RefreshRemotesAsync(ct); _vm.Status = L.Text("AccountListRefreshed");
    }, L.Text("SettingUpOnedrive"));

    private async void ReconnectOneDrive_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RemoteInfo selected) return;
        await RunAsync(async ct =>
        {
            _ = GetEngine();
            if (_remotes is null || !RequireDisconnected()) return;
            if (selected.Type != "onedrive")
                throw new InvalidOperationException(L.Text("SelectAOnedriveProfileInTheListNot"));
            RemoteSetupWindow dialog = new(_remotes, selected.Name) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                _expiredAccounts.Remove(selected.Name);
                await RefreshRemotesAsync(ct);
                _vm.Status = L.Text("OnedriveProfileReauthorized", selected.Name);
            }
        }, L.Text("SigningInToOnedriveAgain"));
    }

    private async void CryptOptions_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RemoteInfo selected) return;
        await RunAsync(async ct =>
        {
            if (_remotes is null || _secrets is null) return;
            if (!selected.IsCrypt)
                throw new InvalidOperationException(L.Text("SelectAnExistingCryptProfile"));
            CryptOptionsWindow dialog = new(_remotes, _secrets, selected.Name, RequireDisconnected) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                await RefreshRemotesAsync(ct);
                _vm.Status = L.Text("CryptSettingsForUpdated", selected.Name);
            }
        }, L.Text("CheckingCryptSettings"));
    }

    private async void NewCrypt_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        _ = GetEngine(); if (_remotes is null || !RequireDisconnected()) return;
        await RefreshRemotesAsync(ct);
        CryptSetupWindow dialog = new(_remotes, _remoteList) { Owner = this };
        dialog.ShowDialog(); await RefreshRemotesAsync(ct); _vm.Status = L.Text("CryptProfilesRefreshed");
    }, L.Text("SettingUpCryptProfile"));

    private async void ImportConfig_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        _ = GetEngine(); if (_remotes is null || _secrets is null || !RequireDisconnected()) return;
        bool backedUp = false;
        void PersistImportedPassword(string? password)
        {
            if (!backedUp) { _secrets.CreateImportBackup(); backedUp = true; }
            _secrets.SavePassword(password);
        }
        ConfigImportWindow dialog = new(_remotes, PersistImportedPassword) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await RefreshRemotesAsync(ct); await _secrets.EncryptAsync(_runner, GetEngine(), ct); UpdateConfigProtection();
            _vm.Status = L.Text("ConfigurationImportedCheckThatExistingMappingsReferenceMatching");
        }
    }, L.Text("ImportingConfiguration"));

    private async void RefreshRemotes_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct => { await RefreshRemotesAsync(ct); _vm.Status = L.Text("AccountsAndProfilesReloaded"); }, L.Text("ReadingConfiguration"));

    private async void EncryptConfig_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_secrets is null || !RequireDisconnected()) return;
        await _secrets.EncryptAsync(_runner, GetEngine(), ct); UpdateConfigProtection(); _vm.Status = L.Text("ConfigurationFileIsEncrypted");
    }, L.Text("EncryptingConfiguration"));

    private async void ImportEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        string? file = AppPathPicker.OpenFile(this, L.Text("SelectTrustedRcloneExe"), L.Text("RcloneEngineRcloneExeRcloneExe"));
        if (file is not null)
        { await _engine.ImportAsync(file, progress: EngineProgress(), cancellationToken: ct); await EngineChangedAsync(ct); }
    }, L.Text("ImportingEngine"));

    private async void DownloadEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        await _engine.DownloadInitialAsync(progress: EngineProgress(), cancellationToken: ct); await EngineChangedAsync(ct);
    }, L.Text("DownloadingOfficialEngine"));

    private async Task EngineChangedAsync(CancellationToken ct)
    {
        _lastUpdate = null; RefreshUpdateText();
        await RefreshAboutAsync(ct); await RefreshRemotesAsync(ct);
        if (_secrets is not null) await _secrets.EncryptAsync(_runner, GetEngine(), ct);
        UpdateConfigProtection(); _vm.Status = L.Text("EngineActivatedDrivesCanBeReconnected");
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null) return;
        _lastUpdate = await _engine.CheckUpdateAsync(ct);
        RefreshUpdateText();
        _vm.Status = L.Text("UpdateCheckComplete");
    }, L.Text("CheckingEngineUpdate"));

    private async void UpdateEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        await _engine.UpdateAsync(progress: EngineProgress(), cancellationToken: ct); await EngineChangedAsync(ct);
    }, L.Text("UpdatingEngine"));

    private async void RollbackEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        await _engine.RollbackAsync(ct); await EngineChangedAsync(ct);
    }, L.Text("ActivatingPreviousEngine"));

    private async void RefreshAbout_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct => { await RefreshAboutAsync(ct); _vm.Status = L.Text("VersionInformationRefreshed"); }, L.Text("ReadingVersionInformation"));

    // ANCHOR SETTINGS_COMMIT: publish the saved model only after disk and autostart succeed.
    private void PersistSettings(AppSettings next)
    {
        var store = _store ?? throw new InvalidOperationException(L.Text("SettingsStoreUnavailable"));
        var previous = _settings;
        bool autostartAttempted = false;
        _paths.SetStorageDirectories(next);
        try
        {
            if (!File.Exists(_paths.SettingsFile)) Directory.Delete(_paths.NewBackupDirectory("check"));
            if (next.StartWithWindows != previous.StartWithWindows)
            {
                autostartAttempted = true;
                WindowsIntegration.SetAutostart(next.StartWithWindows);
            }
            store.Save(next);
            _settings = next;
        }
        catch (Exception original)
        {
            _paths.SetStorageDirectories(previous);
            if (autostartAttempted)
            {
                try { WindowsIntegration.SetAutostart(previous.StartWithWindows); }
                catch (Exception rollback) { throw new AggregateException(L.Text("StartupSettingsRollbackFailed"), original, rollback); }
            }
            throw;
        }
    }

    private void BrowseDefaultCache_Click(object sender, RoutedEventArgs e) => BrowseStorageFolder(DefaultCachePathBox, "WizardDefaultCache");
    private void BrowseBackupPath_Click(object sender, RoutedEventArgs e) => BrowseStorageFolder(BackupPathBox, "WizardBackupFolder");
    private void BrowseStorageFolder(System.Windows.Controls.TextBox box, string label)
    {
        string? folder = AppPathPicker.PickFolder(this, L.Text(label), box.Text);
        if (folder is not null) box.Text = folder;
    }

    private void RefreshUpdateText()
    {
        RefreshComponentButtons();
        _vm.UpdateStatus = _lastUpdate is { } info
        ? L.Text(info.UpdateAvailable ? "AvailableRcloneVDisconnectDrivesBeforeInstalling" : "RcloneVNoNewerStableUpdateFound", info.LatestVersion)
        : L.Text("UpdatesAreCheckedOnlyOnRequest");
    }

    // ANCHOR LANGUAGE_LIVE: preserve mount/engine instances; only refresh presentation.
    private void ApplyLanguage()
    {
        L.Select(_settings.Language);
        RefreshPreferenceChoices();
        RebuildRows();
        if (_engine?.HasEngine != true) _vm.EngineVersion = L.Text("NotConfigured");
        _vm.WinFsp = WindowsIntegration.WinFspVersion();
        UpdateConfigProtection();
        RefreshUpdateText();
        RefreshAppUpdatePresentation();
        if (_tray?.ContextMenuStrip is { } menu)
        {
            foreach (Forms.ToolStripItem item in menu.Items)
                if (item.Tag is string key) item.Text = L.Text(key);
            UpdateTrayText();
        }
    }

    private void UpdateTrayText()
    {
        if (_tray is null) return;
        RefreshTransferTray();
    }

    private void SetupTray()
    {
        _tray = new Forms.NotifyIcon { Text = L.Text("Rclonewinle"), Visible = true };
        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Resources/App.ico"))?.Stream;
        _trayBaseIcon = stream is null ? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone() : BuildTrayBaseIcon(stream, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        _tray.Icon = _trayBaseIcon;
        Forms.ContextMenuStrip menu = new();
        // ANCHOR TRAY_LABELS: keep localization keys on the actual menu items.
        void Add(string key, EventHandler handler)
        {
            Forms.ToolStripItem item = menu.Items.Add(L.Text(key), null, handler);
            item.Tag = key;
        }
        Add("OpenRclonewinle", (_, _) => ShowFromTray());
        menu.Opening += (_, _) => _trayStatusAnchor = Forms.Cursor.Position;
        Add("TrayTransferStatus", (_, _) => Dispatcher.InvokeAsync(ShowTransferStatus, System.Windows.Threading.DispatcherPriority.Background));
        Add("ConnectAll", async (_, _) => await RunAsync(ConnectAllAsync, L.Text("ConnectingDrives")));
        Add("DisconnectAll", async (_, _) => { ShowFromTray(); await RunAsync(DisconnectAllAsync, L.Text("DisconnectingDrives")); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add("Exit", async (_, _) => { ShowFromTray(); await ExitAsync(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
        StartTransferTray();
    }

    private void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); NotifyAppUpdateIfVisible(); NotifyBackupReminderIfVisible(); }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        if (_initialized && _settings.CloseToTray) { Hide(); return; }
        await ExitAsync();
    }

    private async Task ExitAsync()
    {
        if (_vm.IsBusy) { _vm.Status = L.Text("FinishOrCancelTheCurrentOperationBeforeClosing"); return; }
        if (_mounts?.HasRunningMounts == true && !ConfirmDisconnect(await WithPendingUploadsAsync(L.Text("CloseOpenFilesAndFinishTransfersBeforeDisconnecting")))) return;
        await RunAsync(async ct =>
        {
            if (_mounts is not null)
            {
                await _mounts.DisconnectAllAsync(ct);
                if (_mounts.HasRunningMounts) throw new InvalidOperationException(L.Text("DrivesAreStillActiveTheApplicationRemainsOpen"));
                _mounts.StatusChanged -= MountStatusChanged; await _mounts.DisposeAsync();
            }
            DisposeTray();
            _exiting = true; System.Windows.Application.Current.Shutdown();
        }, L.Text("DisconnectingDrivesAndExitingApplication"));
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private void WinFsp_Click(object sender, RoutedEventArgs e) => OpenLink(WindowsIntegration.WinFspReleasePage);
    private void RcloneDocs_Click(object sender, RoutedEventArgs e) => OpenLink("https://rclone.org/commands/rclone_mount/");
    private void OpenLink(string uri) { try { WindowsIntegration.OpenUrl(uri); } catch (Exception ex) { _vm.Status = ex.Message; } }
    private void Licenses_Click(object sender, RoutedEventArgs e) => OpenFolder(Path.Combine(AppContext.BaseDirectory, "licenses"));
    private void OpenFolder(string path) { try { WindowsIntegration.OpenDirectory(path); } catch (Exception ex) { _vm.Status = ex.Message; } }
}
