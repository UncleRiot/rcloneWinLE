using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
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
    private readonly IRcloneRunner _runner = new RcloneProcessRunner();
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
    private bool _exiting;
    private IReadOnlyList<RemoteInfo> _remoteList = [];

    public MainWindow(bool autostart)
    {
        _autostart = autostart;
        InitializeComponent(); DataContext = _vm;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        await RunAsync(async ct =>
        {
            _paths.Initialize();
            _store = new SettingsStore(_paths.SettingsFile);
            _settings = _store.Load();
            _secrets = new ConfigSecrets(_paths);
            _engine = new EngineManager(_paths.EngineDirectory, _runner, () => _mounts?.HasRunningMounts == true);
            await _engine.LoadAsync(ct);
            _remotes = new RemoteConfigurationService(_runner, GetEngine, _paths.ConfigFile, _secrets.EnvironmentForConfig);
            _mounts = new MountService(_runner, GetEngine, _paths.ConfigFile, _secrets.EnvironmentForConfig, _paths.LogDirectory,
                () => _engine.IsChangingEngine);
            _mounts.StatusChanged += MountStatusChanged;
            SetupTray();
            AutostartBox.IsChecked = _settings.StartWithWindows;
            MinimizedBox.IsChecked = _settings.StartMinimized;
            CloseToTrayBox.IsChecked = _settings.CloseToTray;
            _initialized = true;
            RebuildRows();
            // Keep the repair/import/About UI usable if engine or credential checks fail.
            Tabs.SelectedIndex = _engine.HasEngine ? 0 : 2;
            string bundled = Path.Combine(AppContext.BaseDirectory, "Engine", "rclone.exe");
            if (!_engine.HasEngine && File.Exists(bundled)) await _engine.ImportAsync(bundled, progress: EngineProgress(), cancellationToken: ct);
            if (_engine.HasEngine)
            {
                await RefreshRemotesAsync(ct);
                // First-use data already lives in the private directory; encrypt it with rclone itself.
                if (!_secrets.IsEncrypted()) await _secrets.EncryptAsync(_runner, GetEngine(), ct);
            }
            await RefreshAboutAsync(ct);
            RebuildRows();
            if (_settings.StartMinimized || _autostart) Hide();
            List<string> startupErrors = [];
            if (_engine.HasEngine)
                foreach (DriveMapping mapping in _settings.Mappings.Where(x => x.AutoConnect))
                    try { ValidateMapping(mapping); await _mounts.ConnectAsync(mapping, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { startupErrors.Add($"{mapping.MountPoint}: {ex.Message}"); }
            if (!_engine.HasEngine) { Tabs.SelectedIndex = 2; _vm.Status = "Bitte eine Rclone-Engine laden oder importieren."; }
            else _vm.Status = startupErrors.Count == 0 ? "Bereit. Laufwerk auswählen oder hinzufügen." : string.Join(" | ", startupErrors);
        }, "rcloneWinLE wird gestartet …");
        if (!_initialized)
        {
            _tray?.Dispose();
            _exiting = true;
            System.Windows.Application.Current.Shutdown(1);
        }
    }

    private string GetEngine() => _engine?.ActivePath ?? throw new InvalidOperationException("Bitte zuerst unter Engine & About eine Rclone-Engine einrichten.");

    private async Task RunAsync(Func<CancellationToken, Task> action, string status)
    {
        if (_vm.IsBusy) return;
        _vm.IsBusy = true; _vm.Status = status;
        using CancellationTokenSource operation = new(); _operation = operation;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { _vm.Status = "Vorgang abgebrochen."; }
        catch (Exception ex)
        {
            _vm.Status = ex.Message;
            MessageBox.Show(this, ex.Message, "rcloneWinLE", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _operation = null; _vm.IsBusy = false; }
    }

    private IProgress<EngineProgress> EngineProgress() => new Progress<EngineProgress>(p => _vm.Status = p.Message);

    private async Task RefreshRemotesAsync(CancellationToken ct)
    {
        if (_remotes is null) return;
        _remoteList = await _remotes.GetRemotesAsync(ct);
        string? prior = (RemotesGrid.SelectedItem as RemoteInfo)?.Name;
        _vm.Remotes.Clear();
        foreach (RemoteInfo remote in _remoteList.Where(x => MappingValidation.IsOneDrive(x, _remoteList))) _vm.Remotes.Add(remote);
        RemotesGrid.SelectedItem = _vm.Remotes.FirstOrDefault(x => x.Name == prior) ?? _vm.Remotes.FirstOrDefault();
        RebuildRows(); UpdateConfigProtection();
    }

    // SSOT-UX: Die Auswahl der Profile steuert die verfuegbaren Kontoaktionen.
    private void RemotesGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ReconnectButton is null || CryptOptionsButton is null) return;
        RemoteInfo? selected = RemotesGrid.SelectedItem as RemoteInfo;
        ReconnectButton.IsEnabled = selected is { Type: "onedrive" };
        CryptOptionsButton.IsEnabled = selected?.IsCrypt == true;
    }

    private void UpdateConfigProtection() => _vm.ConfigProtection = _secrets?.IsEncrypted() == true
        ? "Konfiguration: mit Rclone verschlüsselt. Der Schlüssel ist per Windows-DPAPI an diesen Benutzer gebunden."
        : "Konfiguration: durch Windows-Benutzerrechte geschützt; Dateiverschlüsselung noch nicht aktiviert.";

    private async Task RefreshAboutAsync(CancellationToken ct)
    {
        _vm.WinFsp = WindowsIntegration.WinFspVersion();
        if (_engine?.HasEngine == true)
        {
            EngineInfo info = await _engine.GetActiveInfoAsync(ct);
            _vm.EngineVersion = "v" + info.Version; _vm.EnginePath = info.Path; _vm.EngineHash = info.Sha256;
        }
        UpdateConfigProtection();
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
    }

    private void MountStatusChanged(object? sender, MountStatus status)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            _vm.Mappings.FirstOrDefault(x => x.Mapping.Id == status.MappingId)?.Update(status);
            if (_tray is not null)
            {
                int count = _vm.Mappings.Count(x => x.Status == "Verbunden");
                _tray.Text = $"rcloneWinLE · {count} Laufwerk(e) verbunden";
            }
        });
    }

    private void ValidateMapping(DriveMapping mapping)
    {
        var errors = MappingValidation.Validate(mapping, _settings.Mappings, _remoteList);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        if (WindowsIntegration.WinFspVersion() == "Nicht gefunden") throw new InvalidOperationException("WinFsp wurde nicht gefunden. Installiere es über den Link unter Engine & About.");
    }

    private bool RequireDisconnected()
    {
        if (_mounts?.HasRunningMounts != true) return true;
        MessageBox.Show(this, "Bitte zuerst alle Laufwerke trennen. Engine und Kontokonfiguration werden während aktiver Mounts nicht verändert.", "rcloneWinLE", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private bool RequireInactive(DriveMapping mapping)
    {
        MountStatus? status = _mounts?.GetStatus(mapping.Id);
        if (status?.ProcessId is null && status?.State is not MountState.Reconnecting and not MountState.Connecting) return true;
        MessageBox.Show(this, "Bitte dieses Laufwerk vor dem Bearbeiten oder Entfernen trennen.", "rcloneWinLE", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void SaveMappings(List<DriveMapping> mappings)
    {
        var previous = _settings.Mappings;
        _settings.Mappings = mappings;
        try { _store?.Save(_settings); }
        catch { _settings.Mappings = previous; throw; }
        RebuildRows();
    }

    private async void AddMapping_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_remotes is null) return;
        await RefreshRemotesAsync(ct);
        if (!_remoteList.Any(x => MappingValidation.IsOneDrive(x, _remoteList)))
        { Tabs.SelectedIndex = 1; _vm.Status = "Zuerst ein OneDrive-Konto anmelden oder eine bestehende rclone.conf importieren."; return; }
        string letter = Enumerable.Range('D', 23).Select(x => ((char)x).ToString()).FirstOrDefault(x =>
            !_settings.Mappings.Any(m => m.DriveLetter == x) && !DriveInfo.GetDrives().Any(d => d.Name.StartsWith(x + ":", StringComparison.OrdinalIgnoreCase))) ?? "O";
        DriveMapping mapping = new() { DriveLetter = letter, RemoteName = _remoteList.First(x => MappingValidation.IsOneDrive(x, _remoteList)).Name };
        MappingEditorWindow dialog = new(mapping, _settings.Mappings, _remoteList, _remotes) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } result) { SaveMappings([.. _settings.Mappings, result]); _vm.Status = "Laufwerk gespeichert."; }
    }, "Laufwerk hinzufügen …");

    private async void EditMapping_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (MappingGrid.SelectedItem is not MappingRow row || _remotes is null || !RequireInactive(row.Mapping)) return;
        await RefreshRemotesAsync(ct);
        MappingEditorWindow dialog = new(row.Mapping, _settings.Mappings, _remoteList, _remotes) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } result)
        {
            DriveMapping before = row.Mapping;
            bool changesCacheIdentity = before.RemoteName != result.RemoteName || before.RemotePath != result.RemotePath ||
                !before.CacheDirectory.Equals(result.CacheDirectory, StringComparison.OrdinalIgnoreCase) || before.CacheMode != result.CacheMode;
            if (changesCacheIdentity && before.CacheMode != VfsCacheMode.Off && Directory.Exists(before.EffectiveCacheDirectory))
            {
                if (MessageBox.Show(this,
                    "Für dieses Laufwerk ist bereits ein Cache vorhanden. Eine Änderung der Cloud-Quelle, des Pfads oder der Cache-Einstellungen kann noch ausstehende Uploads zurücklassen.\n\nDer alte Cache bleibt erhalten. Zum Fortsetzen ausstehender Uploads sind die bisherigen Mapping-Einstellungen nötig.\n\nEinstellungen trotzdem ändern?",
                    "Vorhandenen Cache berücksichtigen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                // Keep the exact previous mapping available even after later settings saves overwrite .bak.
                string history = Path.Combine(_paths.Root, "mapping-history");
                Directory.CreateDirectory(history);
                File.WriteAllText(Path.Combine(history, before.Id.ToString("N") + "-" + Guid.NewGuid().ToString("N") + ".json"),
                    System.Text.Json.JsonSerializer.Serialize(before, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            SaveMappings(_settings.Mappings.Select(x => x.Id == result.Id ? result : x).ToList()); _vm.Status = "Laufwerk gespeichert.";
        }
    }, "Laufwerk bearbeiten …");

    private async void RemoveMapping_Click(object sender, RoutedEventArgs e) => await RunAsync(_ =>
    {
        if (MappingGrid.SelectedItem is not MappingRow row || !RequireInactive(row.Mapping)) return Task.CompletedTask;
        if (MessageBox.Show(this, $"Mapping {row.Letter} ({row.Name}) entfernen?\n\nCloud-Dateien und ein vorhandener Cache bleiben erhalten. Noch ausstehende Cache-Uploads benötigen dasselbe Mapping zur Fortsetzung.", "Laufwerk entfernen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        { SaveMappings(_settings.Mappings.Where(x => x.Id != row.Mapping.Id).ToList()); _vm.Status = "Mapping entfernt; Daten bleiben erhalten."; }
        return Task.CompletedTask;
    }, "Mapping entfernen …");

    private async void Connect_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (MappingGrid.SelectedItem is not MappingRow row || _mounts is null) return;
        ValidateMapping(row.Mapping); await _mounts.ConnectAsync(row.Mapping, ct); _vm.Status = "Verbindungsstatus aktualisiert.";
    }, "Laufwerk verbinden …");

    private async void ConnectAll_Click(object sender, RoutedEventArgs e) => await RunAsync(ConnectAllAsync, "Laufwerke verbinden …");
    private async Task ConnectAllAsync(CancellationToken ct)
    {
        if (_mounts is null) return;
        List<string> errors = [];
        foreach (DriveMapping mapping in _settings.Mappings)
        {
            try { ValidateMapping(mapping); await _mounts.ConnectAsync(mapping, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add(mapping.MountPoint + " " + ex.Message); }
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        _vm.Status = "Alle konfigurierten Laufwerke verbunden.";
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (MappingGrid.SelectedItem is not MappingRow row || _mounts is null) return;
        if (!ConfirmDisconnect(row.Mapping.ReadOnly ? null : _mounts.GetDisconnectWarning(row.Mapping.Id))) return;
        await _mounts.DisconnectAsync(row.Mapping.Id, ct); _vm.Status = "Laufwerk getrennt.";
    }, "Laufwerk trennen …");

    private async void DisconnectAll_Click(object sender, RoutedEventArgs e) => await RunAsync(DisconnectAllAsync, "Laufwerke trennen …");
    private async Task DisconnectAllAsync(CancellationToken ct)
    {
        if (_mounts is null || !ConfirmDisconnect()) return;
        await _mounts.DisconnectAllAsync(ct); _vm.Status = "Alle Laufwerke getrennt.";
    }

    private bool ConfirmDisconnect(string? message = null) => MessageBox.Show(this,
        message ?? "Vor dem Trennen geöffnete Dateien schließen und Dateiübertragungen beenden.\n\nBei aktiviertem Schreibcache können Uploads nach dem Schließen einer Datei noch laufen. Nicht übertragene Cache-Daten bleiben erhalten und benötigen eine erneute Verbindung desselben Mappings.\n\nJetzt trennen?",
        "Laufwerke trennen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private async void Probe_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (MappingGrid.SelectedItem is not MappingRow row || _remotes is null) return;
        await _remotes.ProbeFolderAsync(row.Mapping.RemoteName, row.Mapping.RemotePath, ct);
        _vm.Status = $"Cloud-Ordner für {row.Letter} ist erreichbar (keine Upload-Bestätigung).";
    }, "Cloud-Ordner prüfen …");

    private void OpenDrive_Click(object sender, RoutedEventArgs e)
    {
        if (MappingGrid.SelectedItem is not MappingRow row) return;
        if (_mounts?.GetStatus(row.Mapping.Id).State != MountState.Connected) { _vm.Status = "Bitte das Laufwerk zuerst verbinden."; return; }
        try { WindowsIntegration.OpenDirectory(row.Letter + "\\"); } catch (Exception ex) { _vm.Status = ex.Message; }
    }
    private void MappingGrid_DoubleClick(object sender, MouseButtonEventArgs e) => OpenDrive_Click(sender, e);

    private async void NewOneDrive_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        _ = GetEngine(); if (_remotes is null || !RequireDisconnected()) return;
        RemoteSetupWindow dialog = new(_remotes) { Owner = this };
        dialog.ShowDialog(); await RefreshRemotesAsync(ct); _vm.Status = "Kontoliste aktualisiert.";
    }, "OneDrive einrichten …");

    private async void ReconnectOneDrive_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        _ = GetEngine();
        if (_remotes is null || !RequireDisconnected()) return;
        if (RemotesGrid.SelectedItem is not RemoteInfo selected || selected.Type != "onedrive")
            throw new InvalidOperationException("Bitte in der Liste ein OneDrive-Profil auswählen (kein Crypt-Profil).");
        RemoteSetupWindow dialog = new(_remotes, selected.Name) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await RefreshRemotesAsync(ct);
            _vm.Status = $"OneDrive-Profil '{selected.Name}' erneut autorisiert.";
        }
    }, "OneDrive erneut anmelden …");

    private async void CryptOptions_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_remotes is null || _secrets is null) return;
        if (RemotesGrid.SelectedItem is not RemoteInfo selected || !selected.IsCrypt)
            throw new InvalidOperationException("Bitte ein bestehendes Crypt-Profil auswählen.");
        if (!RequireDisconnected()) return;
        CryptOptionsWindow dialog = new(_remotes, _secrets, selected.Name) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await RefreshRemotesAsync(ct);
            _vm.Status = $"Crypt-Einstellungen für '{selected.Name}' aktualisiert.";
        }
    }, "Crypt-Einstellungen prüfen …");

    private async void NewCrypt_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        _ = GetEngine(); if (_remotes is null || !RequireDisconnected()) return;
        await RefreshRemotesAsync(ct);
        CryptSetupWindow dialog = new(_remotes, _remoteList) { Owner = this };
        dialog.ShowDialog(); await RefreshRemotesAsync(ct); _vm.Status = "Crypt-Profile aktualisiert.";
    }, "Crypt-Profil einrichten …");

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
            _vm.Status = "Konfiguration importiert. Vorhandene Mappings auf passende Profile prüfen.";
        }
    }, "Konfiguration importieren …");

    private async void RefreshRemotes_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct => { await RefreshRemotesAsync(ct); _vm.Status = "Konten und Profile neu eingelesen."; }, "Konfiguration lesen …");

    private async void EncryptConfig_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_secrets is null || !RequireDisconnected()) return;
        await _secrets.EncryptAsync(_runner, GetEngine(), ct); UpdateConfigProtection(); _vm.Status = "Konfigurationsdatei ist verschlüsselt.";
    }, "Konfiguration verschlüsseln …");

    private async void ImportEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        OpenFileDialog dialog = new() { Title = "Vertrauenswürdige rclone.exe auswählen", Filter = "Rclone-Engine (rclone.exe)|rclone.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
        { await _engine.ImportAsync(dialog.FileName, progress: EngineProgress(), cancellationToken: ct); await EngineChangedAsync(ct); }
    }, "Engine importieren …");

    private async void DownloadEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        await _engine.DownloadInitialAsync(progress: EngineProgress(), cancellationToken: ct); await EngineChangedAsync(ct);
    }, "Offizielle Engine laden …");

    private async Task EngineChangedAsync(CancellationToken ct)
    {
        await RefreshAboutAsync(ct); await RefreshRemotesAsync(ct);
        if (_secrets is not null) await _secrets.EncryptAsync(_runner, GetEngine(), ct);
        UpdateConfigProtection(); _vm.Status = "Engine aktiviert. Laufwerke können wieder verbunden werden.";
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null) return;
        EngineUpdateInfo info = await _engine.CheckUpdateAsync(ct);
        _vm.UpdateStatus = info.UpdateAvailable ? $"Verfügbar: Rclone v{info.LatestVersion}. Zum Installieren zuerst Laufwerke trennen." : $"Rclone v{info.LatestVersion}: kein neueres stabiles Update gefunden.";
        _vm.Status = "Updateprüfung abgeschlossen.";
    }, "Engine-Update prüfen …");

    private async void UpdateEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        await _engine.UpdateAsync(progress: EngineProgress(), cancellationToken: ct); await EngineChangedAsync(ct);
    }, "Engine aktualisieren …");

    private async void RollbackEngine_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        if (_engine is null || !RequireDisconnected()) return;
        await _engine.RollbackAsync(ct); await EngineChangedAsync(ct);
    }, "Vorherige Engine aktivieren …");

    private async void RefreshAbout_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct => { await RefreshAboutAsync(ct); _vm.Status = "Versionsinformationen aktualisiert."; }, "Versionsinformationen lesen …");

    private async void SaveSettings_Click(object sender, RoutedEventArgs e) => await RunAsync(_ =>
    {
        bool oldStart = _settings.StartWithWindows, oldMinimized = _settings.StartMinimized, oldTray = _settings.CloseToTray;
        try
        {
            _settings.StartWithWindows = AutostartBox.IsChecked == true; _settings.StartMinimized = MinimizedBox.IsChecked == true; _settings.CloseToTray = CloseToTrayBox.IsChecked == true;
            WindowsIntegration.SetAutostart(_settings.StartWithWindows); _store?.Save(_settings);
            _vm.Status = "Einstellungen gespeichert.";
        }
        catch
        {
            _settings.StartWithWindows = oldStart; _settings.StartMinimized = oldMinimized; _settings.CloseToTray = oldTray;
            WindowsIntegration.SetAutostart(oldStart); throw;
        }
        return Task.CompletedTask;
    }, "Einstellungen speichern …");

    private void SetupTray()
    {
        _tray = new Forms.NotifyIcon { Text = "rcloneWinLE", Visible = true };
        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/App.ico"))?.Stream;
        _tray.Icon = stream is null ? System.Drawing.SystemIcons.Application : new System.Drawing.Icon(stream);
        Forms.ContextMenuStrip menu = new();
        menu.Items.Add("rcloneWinLE öffnen", null, (_, _) => ShowFromTray());
        menu.Items.Add("Alle verbinden", null, async (_, _) => await RunAsync(ConnectAllAsync, "Laufwerke verbinden …"));
        menu.Items.Add("Alle trennen", null, async (_, _) => { ShowFromTray(); await RunAsync(DisconnectAllAsync, "Laufwerke trennen …"); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Beenden", null, async (_, _) => { ShowFromTray(); await ExitAsync(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        if (_initialized && _settings.CloseToTray) { Hide(); return; }
        await ExitAsync();
    }

    private async Task ExitAsync()
    {
        if (_vm.IsBusy) { _vm.Status = "Bitte laufenden Vorgang beenden oder abbrechen, bevor die App geschlossen wird."; return; }
        if (_mounts?.HasRunningMounts == true && !ConfirmDisconnect()) return;
        await RunAsync(async ct =>
        {
            if (_mounts is not null)
            {
                await _mounts.DisconnectAllAsync(ct);
                if (_mounts.HasRunningMounts) throw new InvalidOperationException("Es sind noch Laufwerke aktiv. Die Anwendung bleibt geöffnet.");
                _mounts.StatusChanged -= MountStatusChanged; await _mounts.DisposeAsync();
            }
            _tray?.ContextMenuStrip?.Dispose(); _tray?.Icon?.Dispose(); _tray?.Dispose(); _tray = null;
            _exiting = true; System.Windows.Application.Current.Shutdown();
        }, "Laufwerke trennen und Anwendung beenden …");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private void WinFsp_Click(object sender, RoutedEventArgs e) => OpenLink("https://winfsp.dev/rel/");
    private void RcloneDocs_Click(object sender, RoutedEventArgs e) => OpenLink("https://rclone.org/commands/rclone_mount/");
    private void OpenLink(string uri) { try { WindowsIntegration.OpenUrl(uri); } catch (Exception ex) { _vm.Status = ex.Message; } }
    private void Logs_Click(object sender, RoutedEventArgs e) => OpenFolder(_paths.LogDirectory);
    private void DataFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_paths.Root);
    private void Licenses_Click(object sender, RoutedEventArgs e) => OpenFolder(Path.Combine(AppContext.BaseDirectory, "licenses"));
    private void OpenFolder(string path) { try { WindowsIntegration.OpenDirectory(path); } catch (Exception ex) { _vm.Status = ex.Message; } }
}
