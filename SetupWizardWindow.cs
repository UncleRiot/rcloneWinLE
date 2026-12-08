using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

// ANCHOR WIZARD_DRAFT: existing editors work against a private configuration and a
// detached settings object. The live settings/engine are published only by the final commit.
public sealed class SetupWizardWindow : Window
{
    private static readonly string[] Steps = ["WizardGeneral", "WizardEngine", "WizardAccounts", "WizardStorage", "WizardMappings", "WizardReview"];
    private readonly AppPaths _paths;
    private readonly AppPaths _stage;
    private readonly IRcloneRunner _runner;
    private readonly ConfigSecrets _secrets;
    private readonly EngineManager _stagedEngine;
    private readonly RemoteConfigurationService _remotes;
    private readonly string? _liveEngine;
    private EngineInfo? _liveInfo;
    private string? _winFspVersion;
    private EngineUpdateInfo? _rcloneUpdate;
    private EngineUpdateInfo? _winFspUpdate;
    private readonly bool _initial;
    private readonly byte[] _originalSettings;
    private readonly Func<bool> _hasActiveMounts;
    private readonly Func<SetupWizardWindow, CancellationToken, Task> _commit;
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = Steps.Length, Height = 8 };
    private readonly TextBlock _heading = new() { FontSize = 20, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _stepText = new() { Margin = new Thickness(0, 4, 0, 6) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button _back = new();
    private readonly Button _next = new();
    private readonly Button _exit = new();
    private readonly StackPanel _body = new() { Margin = new Thickness(0, 12, 6, 8) };
    private IReadOnlyList<RemoteInfo> _remoteList = [];
    private EngineInfo? _candidate;
    private int _page;
    private bool _busy;
    private bool _committed;
    private bool _credentialsChanged;
    private bool _draftHealthy = true;
    private bool _rendering;
    private CancellationTokenSource? _workCancellation;
    private CancellationToken WorkToken => _workCancellation?.Token ?? CancellationToken.None;
    public AppSettings Draft { get; private set; }
    public string? CandidateEngine => _candidate?.Path;
    public bool CredentialsChanged => _credentialsChanged;
    public bool HasChanges => _credentialsChanged || _candidate is not null || SettingsChanged();

    public SetupWizardWindow(AppPaths paths, AppPaths stage, AppSettings settings, IRcloneRunner runner,
        string? liveEngine, bool initial, Func<bool> hasActiveMounts,
        Func<SetupWizardWindow, CancellationToken, Task> commit)
    {
        _paths = paths; _stage = stage; _runner = runner; _liveEngine = liveEngine;
        _initial = initial; _hasActiveMounts = hasActiveMounts; _commit = commit;
        _originalSettings = SettingsStore.Serialize(settings);
        Draft = SettingsStore.Deserialize(_originalSettings);
        _secrets = new ConfigSecrets(stage);
        _stagedEngine = new EngineManager(stage.EngineDirectory, runner, () => false);
        _remotes = new RemoteConfigurationService(runner, GetEngine, stage.ConfigFile, _secrets.EnvironmentForConfig, keepInternalBackup: false);
        SetResourceReference(StyleProperty, typeof(Window));
        Width = 760; Height = 610; MinWidth = 640; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new StackPanel(); top.Children.Add(_heading); top.Children.Add(_stepText); top.Children.Add(_progress);
        root.Children.Add(top);
        _scroll.Content = _body; Grid.SetRow(_scroll, 1); root.Children.Add(_scroll);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        var footer = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _next.Style = (Style)FindResource("AccentButton");
        _exit.Click += (_, _) => { if (_busy) _workCancellation?.Cancel(); else Close(); };
        _back.Click += (_, _) => { if (_page > 0) { _page--; _status.Text = string.Empty; Render(); } };
        _next.Click += async (_, _) =>
        {
            if (_busy || !CanAdvance()) return;
            if (_page < Steps.Length - 1)
            {
                if (_page == 3)
                {
                    try { _paths.ValidateStorage(Draft); }
                    catch (Exception ex) { _status.Text = ex.Message; return; }
                }
                _page++; _status.Text = string.Empty; Render(); return;
            }
            if (!_initial && !HasChanges) { Close(); return; }
            await RunAsync(async () =>
            {
                ValidateCommit();
                if (!_secrets.IsEncrypted())
                {
                    await _secrets.EncryptAsync(_runner, GetEngine(), WorkToken);
                    _credentialsChanged = true;
                }
                await _commit(this, WorkToken);
                _committed = true;
                DialogResult = true;
            });
        };
        DockPanel.SetDock(_exit, Dock.Left); footer.Children.Add(_exit);
        right.Children.Add(_back); right.Children.Add(_next); footer.Children.Add(right);
        Grid.SetRow(footer, 3); root.Children.Add(footer); Content = root;
        Closing += OnClosing;
        Activated += (_, _) =>
        {
            if (_page != 1 || _busy) return;
            string? version = WindowsIntegration.FindWinFspVersion();
            if (version != _winFspVersion) Render();
        };
        Render();
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        await _stagedEngine.LoadAsync(ct);
        if (!string.IsNullOrEmpty(_liveEngine) && File.Exists(_liveEngine))
        {
            try { _liveInfo = await _stagedEngine.ProbeAsync(_liveEngine, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _status.Text = ex.Message; }
        }
        if (HasEngine)
        {
            try { await RefreshRemotesAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _status.Text = ex.Message; }
        }
    }

    // ANCHOR WIZARD_PREREQUISITES: only a successfully probed engine qualifies;
    // WinFsp detection is shared with the mount/commit checks.
    private EngineInfo? SelectedEngine => _candidate ?? _liveInfo;
    private bool HasEngine => SelectedEngine is { } engine && File.Exists(engine.Path);
    private bool HasAccount => _remoteList.Any(x => MappingValidation.IsOneDrive(x, _remoteList));
    private bool CanAdvance() => _page switch
    {
        1 => HasEngine && WindowsIntegration.FindWinFspVersion() is not null,
        2 => !_initial || HasAccount,
        4 => !_initial || Draft.Mappings.Count > 0,
        _ => true
    };
    private string GetEngine() => HasEngine ? SelectedEngine!.Path : throw new InvalidOperationException(L.Text("SetUpAnRcloneEngineUnderAboutEngine"));
    private bool SettingsChanged()
    {
        try { return !_originalSettings.AsSpan().SequenceEqual(SettingsStore.Serialize(Draft)); }
        catch (Exception) { return true; }
    }
    private async Task RefreshRemotesAsync(CancellationToken ct = default) => _remoteList = await _remotes.GetRemotesAsync(ct);
    private bool CanModifyAccounts()
    {
        if (!HasEngine) { _status.Text = L.Text("SetUpAnRcloneEngineUnderAboutEngine"); return false; }
        if (_hasActiveMounts()) { _status.Text = L.Text("DisconnectAllDrivesFirstEngineAndAccountConfiguration"); return false; }
        return true;
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_committed) return;
        if (_busy) { e.Cancel = true; _workCancellation?.Cancel(); return; }
        if (HasChanges && AppDialogs.Show(this, L.Text("WizardDiscardConfirm"), L.Text("WizardTitle"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
    }
    private async Task RunAsync(Func<Task> work)
    {
        if (_busy) return;
        using var cancellation = new CancellationTokenSource();
        _workCancellation = cancellation;
        _busy = true; _body.IsEnabled = _back.IsEnabled = _next.IsEnabled = false;
        _exit.Content = L.Text("Cancel"); _exit.IsEnabled = true;
        _status.Text = string.Empty;
        try { await work(); }
        catch (OperationCanceledException) { _status.Text = L.Text("OperationCanceled"); }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally
        {
            _busy = false; _workCancellation = null;
            if (!_committed) { _body.IsEnabled = _exit.IsEnabled = true; Render(); }
        }
    }
    private void Render()
    {
        if (_rendering || _committed) return;
        _rendering = true;
        try
        {
            Title = L.Text("WizardTitle"); _heading.Text = L.Text(Steps[_page]);
            _stepText.Text = L.Text("WizardProgress", _page + 1, Steps.Length);
            _progress.Value = _page + 1;
            _back.Content = L.Text("WizardBack"); _back.IsEnabled = _page > 0 && !_busy;
            _exit.Content = L.Text("WizardExit");
            _next.Content = L.Text(_page < Steps.Length - 1 ? "Next" : (_initial || HasChanges ? "WizardSave" : "WizardDone"));
            _next.IsEnabled = !_busy && CanAdvance();
            _body.Children.Clear(); _scroll.ScrollToTop();
            switch (_page)
            {
                case 0: GeneralPage(); break;
                case 1: EnginePage(); break;
                case 2: AccountsPage(); break;
                case 3: StoragePage(); break;
                case 4: MappingPage(); break;
                case 5: ReviewPage(); break;
            }
        }
        finally { _rendering = false; }
    }
    private void Paragraph(string key, params object?[] args) => _body.Children.Add(new TextBlock
    {
        Text = L.Text(key, args), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10)
    });
    private void Check(string key, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = L.Text(key), IsChecked = value };
        box.Checked += (_, _) => set(true); box.Unchecked += (_, _) => set(false);
        _body.Children.Add(box);
    }
    private WrapPanel Actions()
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) }; _body.Children.Add(panel); return panel;
    }
    private static void AddAction(WrapPanel panel, string key, RoutedEventHandler handler, bool enabled = true)
    {
        var button = new Button { Content = L.Text(key), IsEnabled = enabled };
        button.Click += handler; panel.Children.Add(button);
    }
    private void GeneralPage()
    {
        Paragraph(_initial ? "WizardInitialIntro" : "WizardExistingIntro");
        Paragraph("Language");
        var languages = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = L.Choices(), DisplayMemberPath = "DisplayName", SelectedValuePath = "Code", SelectedValue = L.NormalizeSelection(Draft.Language) };
        languages.SelectionChanged += (_, _) =>
        {
            if (_rendering || languages.SelectedValue is not string code || code == Draft.Language) return;
            Draft.Language = code; L.Select(code); Render();
        };
        _body.Children.Add(languages);
        Paragraph("ThemeAppearance");
        var themes = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = ThemePresentation.Choices(), DisplayMemberPath = "DisplayName", SelectedValuePath = "Mode", SelectedValue = Draft.Theme };
        System.Windows.Automation.AutomationProperties.SetName(themes, L.Text("ThemeAppearance"));
        themes.SelectionChanged += (_, _) =>
        {
            if (_rendering || themes.SelectedValue is not AppTheme mode || mode == Draft.Theme) return;
            try
            {
                ThemePresentation.Apply(mode);
                Draft.Theme = mode;
            }
            catch (Exception ex)
            {
                ThemePresentation.Apply(Draft.Theme);
                themes.SelectedValue = Draft.Theme;
                _status.Text = ex.Message;
            }
        };
        _body.Children.Add(themes);
        Paragraph("VisualTheme");
        var visualThemes = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = ThemePresentation.VisualChoices(_paths), DisplayMemberPath = "DisplayName", SelectedValuePath = "Id" };
        visualThemes.SelectedValue = ThemePresentation.Catalog(_paths).Load(Draft.VisualThemeId).Id;
        System.Windows.Automation.AutomationProperties.SetName(visualThemes, L.Text("VisualTheme"));
        visualThemes.SelectionChanged += (_, _) =>
        {
            if (!_rendering && visualThemes.SelectedValue is string id) Draft.VisualThemeId = id;
        };
        _body.Children.Add(visualThemes);
        Check("VisualThemeReducedMotion", Draft.VisualThemeReducedMotion, value => Draft.VisualThemeReducedMotion = value);
        Check("AppAutoUpdate", Draft.AutoCheckForUpdates, value => Draft.AutoCheckForUpdates = value);
        Check("StartRclonewinleAtWindowsSignIn", Draft.StartWithWindows, value => Draft.StartWithWindows = value);
        Check("StartInTheNotificationArea", Draft.StartMinimized, value => Draft.StartMinimized = value);
        Check("KeepRunningInTheNotificationAreaWhenThe", Draft.CloseToTray, value => Draft.CloseToTray = value);
    }
    private void ComponentTitle(string key) => _body.Children.Add(new TextBlock
    {
        Text = L.Text(key), FontSize = 16, FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 12, 0, 2)
    });
    private void EnginePage()
    {
        var installed = WindowsIntegration.FindWinFspVersion();
        if (installed != _winFspVersion) _winFspUpdate = null;
        _winFspVersion = installed;
        ComponentTitle("WizardRcloneComponent");
        Paragraph("WizardRclonePurpose");
        if (HasEngine)
        {
            var current = SelectedEngine!.Version;
            var row = ComponentStatus("WizardComponentReady", "v" + current);
            AddAction(row, "CheckForUpdates", async (_, _) => await RunAsync(async () =>
            {
                _rcloneUpdate = null;
                _status.Text = L.Text("CheckingEngineUpdate");
                _rcloneUpdate = await _stagedEngine.CheckUpdateForVersionAsync(current, WorkToken);
                _status.Text = string.Empty;
            }));
            if (_rcloneUpdate is { } update && update.CurrentVersion == current)
            {
                Paragraph(update.UpdateAvailable ? "WizardUpdateAvailable" : "WizardNoUpdate", update.LatestVersion);
                if (update.UpdateAvailable)
                    AddAction(Actions(), "UpdateEngine", async (_, _) => await RunAsync(async () =>
                    {
                        _candidate = await _stagedEngine.DownloadOfficialAsync(update.LatestVersion, Progress(), WorkToken);
                        _rcloneUpdate = null;
                        await RefreshRemotesAsync(WorkToken);
                        _status.Text = L.Text("WizardEnginePrepared");
                    }));
                if (update.UpdateAvailable && _hasActiveMounts()) Paragraph("WizardActiveEnginePreparation");
            }
        }
        else
        {
            Paragraph(string.IsNullOrEmpty(_liveEngine) || !File.Exists(_liveEngine) ? "WizardComponentMissing" : "WizardEngineInvalid");
            // ANCHOR WIZARD_ENGINE_PREPARATION: only the private engine manager changes here;
            // active mounts are checked at commit, not while preparing an engine.
            var actions = Actions();
            string bundled = Path.Combine(_paths.Root, "Engine", "rclone.exe");
            if (File.Exists(bundled))
                AddAction(actions, "WizardUseBundledEngine", async (_, _) => await RunAsync(async () =>
                {
                    _candidate = await _stagedEngine.ImportAsync(bundled, progress: Progress(), cancellationToken: WorkToken);
                    await RefreshRemotesAsync(WorkToken);
                }));
            AddAction(actions, "ImportEngineFile", async (_, _) =>
            {
                string? file = AppPathPicker.OpenFile(this, L.Text("SelectTrustedRcloneExe"), L.Text("RcloneEngineRcloneExeRcloneExe"));
                if (file is not null) await RunAsync(async () =>
                {
                    _candidate = await _stagedEngine.ImportAsync(file, progress: Progress(), cancellationToken: WorkToken);
                    await RefreshRemotesAsync(WorkToken);
                });
            });
            AddAction(actions, "WizardDownloadRclone", async (_, _) => await RunAsync(async () =>
            {
                _candidate = await _stagedEngine.DownloadOfficialAsync(progress: Progress(), cancellationToken: WorkToken);
                await RefreshRemotesAsync(WorkToken);
            }));
            if (_hasActiveMounts()) Paragraph("WizardActiveEnginePreparation");
        }
        _body.Children.Add(new Separator());
        ComponentTitle("Winfsp");
        Paragraph("WizardWinFspPurpose");
        if (_winFspVersion is { } version)
        {
            var row = ComponentStatus("WizardWinFspReady", version);
            AddAction(row, "CheckForUpdates", async (_, _) => await RunAsync(async () =>
            {
                _winFspUpdate = null;
                _status.Text = L.Text("WizardCheckingWinFspUpdate");
                _winFspUpdate = await WindowsIntegration.CheckWinFspUpdateAsync(version, WorkToken);
                _status.Text = string.Empty;
            }));
            if (_winFspUpdate is { } update && update.CurrentVersion == version)
            {
                Paragraph(update.UpdateAvailable ? "WizardUpdateAvailable" : "WizardNoUpdate", update.LatestVersion);
                if (update.UpdateAvailable)
                {
                    AddAction(Actions(), "WizardOpenWinFspDownload", (_, _) => OpenWinFspRelease());
                    if (_hasActiveMounts()) Paragraph("WizardWinFspDisconnectBeforeUpdate");
                }
            }
        }
        else
        {
            Paragraph("WizardWinFspMissing");
            var actions = Actions();
            AddAction(actions, "WizardOpenWinFspDownload", (_, _) => OpenWinFspRelease());
            AddAction(actions, "WizardCheckInstallation", (_, _) => Render());
        }
        _body.Children.Add(new Separator());
        Paragraph(HasEngine && _winFspVersion is not null ? "WizardRequirementsMet" : "WizardRequirementsMissing");
    }
    private WrapPanel ComponentStatus(string key, string version)
    {
        var row = Actions();
        row.Children.Add(new TextBlock { Text = L.Text(key, version), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0) });
        return row;
    }
    private void OpenWinFspRelease()
    {
        try { WindowsIntegration.OpenUrl(WindowsIntegration.WinFspReleasePage); }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
    private IProgress<EngineProgress> Progress() => new Progress<EngineProgress>(value => _status.Text = value.Message);
    private void AccountsPage()
    {
        Paragraph(HasAccount ? "WizardAccountsReady" : "WizardAccountsInfo");
        if (!HasEngine) Paragraph("SetUpAnRcloneEngineUnderAboutEngine");
        var list = new ListBox { MinHeight = 120, MaxHeight = 210 };
        foreach (var remote in _remoteList.Where(x => MappingValidation.IsOneDrive(x, _remoteList)))
            list.Items.Add(new ListBoxItem { Content = AccountDisplay(remote), Tag = remote });
        _body.Children.Add(list); list.SelectedIndex = 0;
        bool editable = HasEngine && !_hasActiveMounts();
        if (editable) Paragraph("WizardAccountExternalWarning");
        var actions = Actions();
        AddAction(actions, "SignInToOnedrive", async (_, _) => await AccountDialogAsync(() => new RemoteSetupWindow(_remotes) { Owner = this }.ShowDialog() == true), editable);
        AddAction(actions, "SignInAgain", async (_, _) =>
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is RemoteInfo { Type: "onedrive" } selected)
                await AccountDialogAsync(() => new RemoteSetupWindow(_remotes, selected.Name) { Owner = this }.ShowDialog() == true);
        }, editable);
        AddAction(actions, "CreateCryptProfile2", async (_, _) => await AccountDialogAsync(() => new CryptSetupWindow(_remotes, _remoteList) { Owner = this }.ShowDialog() == true), editable);
        AddAction(actions, "ReviewCrypt", async (_, _) =>
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is RemoteInfo { IsCrypt: true } selected)
            {
                if (editable) await AccountDialogAsync(() => new CryptOptionsWindow(_remotes, _secrets, selected.Name) { Owner = this }.ShowDialog() == true);
                else await RunAsync(async () =>
                {
                    var options = await _remotes.GetCryptOptionsAsync(selected.Name, WorkToken);
                    AppDialogs.Show(this, L.Text("WizardCryptReview", options.Name, options.Remote, options.FilenameEncryption,
                        L.Text(options.DirectoryNameEncryption ? "Yes" : "No")), L.Text("ReviewCrypt"));
                });
            }
        }, HasEngine);
        AddAction(actions, "RclonewinleImportConfiguration", async (_, _) => await AccountDialogAsync(() => new ConfigImportWindow(_remotes, _secrets.SavePassword) { Owner = this }.ShowDialog() == true), editable);
        if (_hasActiveMounts()) Paragraph("WizardActiveReview");
    }
    private async Task AccountDialogAsync(Func<bool> dialog)
    {
        if (!CanModifyAccounts()) return;
        await RunAsync(() => ChangeDraftConfigAsync(() => Task.FromResult(dialog())));
    }
    // ANCHOR WIZARD_ACCOUNT_ROLLBACK: cancel/failure restores the draft pair, not live files.
    private async Task ChangeDraftConfigAsync(Func<Task<bool>> change)
    {
        byte[] original = File.ReadAllBytes(_stage.ConfigFile);
        byte[]? key = File.Exists(_stage.SecretFile) ? File.ReadAllBytes(_stage.SecretFile) : null;
        bool changed = false;
        try
        {
            if (await change())
            {
                await _secrets.EncryptAsync(_runner, GetEngine(), WorkToken);
                await RefreshRemotesAsync(WorkToken);
                _credentialsChanged = changed = true;
            }
        }
        finally
        {
            if (!changed)
            {
                try
                {
                    File.WriteAllBytes(_stage.ConfigFile, original);
                    if (key is null) { if (File.Exists(_stage.SecretFile)) File.Delete(_stage.SecretFile); }
                    else File.WriteAllBytes(_stage.SecretFile, key);
                }
                catch (Exception) { _draftHealthy = false; throw; }
            }
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(original);
            if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }
    private void StoragePage()
    {
        Paragraph("WizardStorageInfo");
        FolderField("WizardDefaultCache", Draft.DefaultCacheDirectory, _paths.DefaultCacheDirectory, value => Draft.DefaultCacheDirectory = value);
        FolderField("WizardBackupFolder", Draft.BackupDirectory, _paths.DefaultBackupDirectory, value => Draft.BackupDirectory = value);
        Paragraph("WizardFixedRoot", _paths.Root);
    }
    private void FolderField(string label, string value, string defaultPath, Action<string> set)
    {
        Paragraph(label);
        var panel = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var browse = new Button { Content = L.Text("Browse") }; DockPanel.SetDock(browse, Dock.Right);
        var reset = new Button { Content = L.Text("WizardUseDefault") }; DockPanel.SetDock(reset, Dock.Right);
        var text = new TextBox { Text = string.IsNullOrWhiteSpace(value) ? defaultPath : value };
        text.TextChanged += (_, _) => set(AppPaths.NormalizeSelection(text.Text, defaultPath));
        browse.Click += (_, _) =>
        {
            string? folder = AppPathPicker.PickFolder(this, L.Text(label), text.Text);
            if (folder is not null) text.Text = folder;
        };
        reset.Click += (_, _) => text.Text = defaultPath;
        panel.Children.Add(reset); panel.Children.Add(browse); panel.Children.Add(text); _body.Children.Add(panel);
    }
    private void MappingPage()
    {
        Paragraph(Draft.Mappings.Count > 0 ? "WizardMappingsReady" : "WizardMappingsInfo");
        var list = new ListBox { MinHeight = 120, MaxHeight = 240 };
        foreach (var mapping in Draft.Mappings)
            list.Items.Add(new ListBoxItem { Content = L.Text("WizardMappingLine", mapping.MountPoint, mapping.Name, mapping.RemoteSource), Tag = mapping });
        list.SelectedIndex = 0; _body.Children.Add(list);
        var actions = Actions();
        AddAction(actions, "AddDrive", (_, _) =>
        {
            var remote = _remoteList.FirstOrDefault(x => MappingValidation.IsOneDrive(x, _remoteList));
            if (remote is null) { _status.Text = L.Text("SignInToOnedriveOrImportAnExisting"); return; }
            var letter = Enumerable.Range('D', 23).Select(x => ((char)x).ToString()).FirstOrDefault(x =>
                !Draft.Mappings.Any(m => m.DriveLetter.Equals(x, StringComparison.OrdinalIgnoreCase)) &&
                !DriveInfo.GetDrives().Any(d => d.Name.StartsWith(x + ":", StringComparison.OrdinalIgnoreCase))) ?? "O";
            try
            {
                var mapping = new DriveMapping { DriveLetter = letter, RemoteName = remote.Name, CentralCacheDirectory = _paths.ResolveCacheDirectory(Draft.DefaultCacheDirectory) };
                _paths.BindCacheRoot(Draft);
                var dialog = new MappingEditorWindow(mapping, Draft.Mappings, _remoteList, _remotes) { Owner = this };
                if (dialog.ShowDialog() == true && dialog.Result is { } result) { Draft.Mappings.Add(result); Render(); }
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        }, HasEngine);
        AddAction(actions, "Edit", (_, _) =>
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not DriveMapping mapping) return;
            _paths.BindCacheRoot(Draft);
            var dialog = new MappingEditorWindow(mapping, Draft.Mappings, _remoteList, _remotes) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is { } result)
            {
                Draft.Mappings[Draft.Mappings.IndexOf(mapping)] = result; Render();
            }
        }, HasEngine);
        AddAction(actions, "RemoveDrive", (_, _) =>
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is DriveMapping mapping && AppDialogs.Show(this,
                L.Text("RemoveMappingNNcloudFilesAndAnyExisting", mapping.MountPoint, mapping.Name), L.Text("RemoveDrive"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            { Draft.Mappings.Remove(mapping); Render(); }
        });
    }
    private void ReviewPage()
    {
        Paragraph(_initial || HasChanges ? "WizardPendingReview" : "WizardNoChanges");
        Paragraph("WizardReviewGeneral", L.Choices().FirstOrDefault(x => x.Code == Draft.Language)?.DisplayName ?? Draft.Language,
            YesNo(Draft.StartWithWindows), YesNo(Draft.StartMinimized), YesNo(Draft.CloseToTray));
        Paragraph("AppAutoUpdateReview", YesNo(Draft.AutoCheckForUpdates));
        Paragraph("WizardReviewTheme", ThemePresentation.DisplayName(Draft.Theme));
        Paragraph("VisualThemeReview", ThemePresentation.VisualChoices(_paths).FirstOrDefault(x => x.Id == Draft.VisualThemeId)?.DisplayName ?? L.Text("VisualThemeDefault"), YesNo(Draft.VisualThemeReducedMotion));
        Paragraph("WizardEngineStatus", HasEngine ? "v" + SelectedEngine!.Version : L.Text("NotConfigured"));
        Paragraph("WizardWinFspStatus", WindowsIntegration.WinFspVersion());
        Paragraph("WizardReviewAccounts", string.Join(", ", _remoteList.Where(x => MappingValidation.IsOneDrive(x, _remoteList)).Select(AccountDisplay)));
        Paragraph("WizardReviewPaths", DisplayPath(Draft.DefaultCacheDirectory, _paths.DefaultCacheDirectory), DisplayPath(Draft.BackupDirectory, _paths.DefaultBackupDirectory));
        foreach (var m in Draft.Mappings)
        {
            Paragraph("WizardMappingLine", m.MountPoint, m.Name, m.RemoteSource);
            Paragraph("WizardMappingDetails", L.Text(m.CacheMode.ToString()), m.CacheDirectory, m.CacheMaxSizeGiB, m.CacheMaxAgeHours,
                YesNo(m.NetworkMode), YesNo(m.ReadOnly), YesNo(m.AutoConnect), YesNo(m.AutoReconnect));
        }
        if (_hasActiveMounts() && (_initial || HasChanges)) Paragraph("WizardActiveReview");
    }
    private static string AccountDisplay(RemoteInfo remote) => remote.IsCrypt
        ? L.Text("WizardAccountCrypt", remote.Name, remote.Target)
        : L.Text("WizardAccountOneDrive", remote.Name);
    private static string DisplayPath(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
    private static string YesNo(bool value) => L.Text(value ? "Yes" : "No");
    private void ValidateCommit()
    {
        if (!_draftHealthy) throw new InvalidOperationException(L.Text("WizardDraftInvalid"));
        if (_hasActiveMounts()) throw new InvalidOperationException(L.Text("DisconnectAllDrivesFirstEngineAndAccountConfiguration"));
        SettingsStore.Validate(Draft);
        if (!HasEngine) throw new InvalidOperationException(L.Text("SetUpAnRcloneEngineUnderAboutEngine"));
        if (_initial && Draft.Mappings.Count == 0) throw new InvalidOperationException(L.Text("WizardMappingRequired"));
        if (Draft.Mappings.Count > 0 && WindowsIntegration.FindWinFspVersion() is null)
            throw new InvalidOperationException(L.Text("WinfspWasNotFoundInstallItUsingThe"));
        foreach (var mapping in Draft.Mappings)
        {
            var errors = MappingValidation.Validate(mapping, Draft.Mappings, _remoteList);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
        _paths.ValidateStorage(Draft);
    }
    public PortableSettings CreateCommitData() => new(Draft,
        _credentialsChanged ? File.ReadAllBytes(_stage.ConfigFile) : null,
        _credentialsChanged ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(_secrets.ReadPassword()) : null);
}
