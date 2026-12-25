using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR SETTINGS_APPLY: Settings and Tools share one action bar. Controls hold drafts only;
    // nothing is persisted before "Apply" and its confirmation, "Discard" reloads the saved values.
    private bool _backupReminderPending;

    // The names of the changed areas; empty when there is no draft.
    private List<string> DraftAreas()
    {
        List<string> areas = [];
        if (LanguageBox.SelectedValue is string language && language != L.NormalizeSelection(_settings.Language))
            areas.Add(L.Text("Language"));
        if ((ThemeBox.SelectedValue is AppTheme theme && theme != _settings.Theme) || HasVisualThemeDraft)
            areas.Add(L.Text("ThemeAppearance"));
        if ((AutostartBox.IsChecked == true) != _settings.StartWithWindows ||
            (MinimizedBox.IsChecked == true) != _settings.StartMinimized ||
            (CloseToTrayBox.IsChecked == true) != _settings.CloseToTray ||
            (MountNotifyBox.IsChecked == true) != _settings.MountNotifications)
            areas.Add(L.Text("StartupBehavior"));
        if (HasCacheDraft) areas.Add(L.Text("Cache"));
        if (HasBackupFolderDraft || BackupReminderBox.Text.Trim() !=
            _settings.BackupReminderStarts.ToString(System.Globalization.CultureInfo.CurrentCulture))
            areas.Add(L.Text("Backup"));
        if ((AppAutoUpdateBox.IsChecked == true) != _settings.AutoCheckForUpdates) areas.Add(L.Text("AppUpdates"));
        return areas;
    }

    private bool HasCacheDraft => DefaultCachePathBox.Text.Trim() != _paths.ResolveCacheDirectory(_settings.DefaultCacheDirectory);
    private bool HasBackupFolderDraft => BackupPathBox.Text.Trim() != _paths.ResolveBackupDirectory(_settings.BackupDirectory);

    private void UpdateApplyBar()
    {
        bool draft = DraftAreas().Count > 0;
        ApplyButton.IsEnabled = draft;
        DiscardButton.IsEnabled = draft;
        DraftText.Visibility = draft ? Visibility.Visible : Visibility.Hidden;
        ApplyBar.Visibility = IsApplyTab(Tabs.SelectedItem) ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsApplyTab(object? tab) => ReferenceEquals(tab, SettingsTab) || ReferenceEquals(tab, ToolsTab);

    private void Draft_SelectionChanged(object sender, SelectionChangedEventArgs e) => DraftChanged();
    private void Draft_Click(object sender, RoutedEventArgs e) => DraftChanged();
    private void Draft_TextChanged(object sender, TextChangedEventArgs e) => DraftChanged();

    private void DraftChanged()
    {
        if (!_loadingSettingsControls && _initialized) UpdateApplyBar();
    }

    private bool Ask(string message) => AppDialogs.Show(this, message, L.Text("Rclonewinle"),
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void ApplyAll_Click(object sender, RoutedEventArgs e)
    {
        var areas = DraftAreas();
        if (areas.Count > 0 && Ask(L.Text("ConfirmApplySettings", string.Join(", ", areas)))) await ApplyDraftsAsync();
    }

    private void DiscardAll_Click(object sender, RoutedEventArgs e)
    {
        if (_initialized && !_vm.IsBusy) LoadSettingsControls();
    }

    // Leaving both pages with a draft must not silently keep a preview that was never saved.
    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || !ReferenceEquals(e.OriginalSource, Tabs)) return;
        UpdateApplyBar();
        RefreshTransferTray();
        if (Tabs.SelectedItem == ToolsTab && LogsTab.IsSelected) RefreshTransferLog();
        if (_vm.IsBusy || !e.RemovedItems.Cast<object>().Any(IsApplyTab) || IsApplyTab(Tabs.SelectedItem)) return;
        _ = Dispatcher.BeginInvoke(async () =>
        {
            var areas = DraftAreas();
            if (areas.Count == 0 || _vm.IsBusy) return;
            if (Ask(L.Text("ConfirmApplyOnLeave", string.Join(", ", areas)))) await ApplyDraftsAsync();
            else LoadSettingsControls();
        });
    }

    // ANCHOR THEME_COMMIT, STARTUP_SETTINGS, VISUAL_THEME_COMMIT: one confirmed commit for all
    // drafts; no remount, no restart.
    private async Task ApplyDraftsAsync()
    {
        if (!_initialized || _vm.IsBusy || _store is null) return;
        bool updateCheckChanged = (AppAutoUpdateBox.IsChecked == true) != _settings.AutoCheckForUpdates;
        bool applied = false;
        await RunAsync(async ct =>
        {
            var next = SettingsStore.Clone(_settings);
            if (LanguageBox.SelectedValue is string language) next.Language = L.NormalizeSelection(language);
            if (ThemeBox.SelectedValue is AppTheme theme) next.Theme = theme;
            if (VisualThemeBox.SelectedValue is string visual) next.VisualThemeId = visual;
            next.VisualThemeReducedMotion = VisualThemeMotionBox.IsChecked == true;
            next.StartWithWindows = AutostartBox.IsChecked == true;
            next.StartMinimized = MinimizedBox.IsChecked == true;
            next.CloseToTray = CloseToTrayBox.IsChecked == true;
            next.MountNotifications = MountNotifyBox.IsChecked == true;
            next.AutoCheckForUpdates = AppAutoUpdateBox.IsChecked == true;
            if (!int.TryParse(BackupReminderBox.Text.Trim(), out int reminder) || reminder is < 0 or > BackupSchedule.MaxReminderStarts)
                throw new InvalidOperationException(L.Text("BackupReminderInvalid"));
            next.BackupReminderStarts = reminder;
            if (HasCacheDraft || HasBackupFolderDraft)
            {
                next.DefaultCacheDirectory = AppPaths.NormalizeSelection(DefaultCachePathBox.Text, _paths.DefaultCacheDirectory);
                next.BackupDirectory = AppPaths.NormalizeSelection(BackupPathBox.Text, _paths.DefaultBackupDirectory);
                await PrepareCacheSettingsAsync(next, _settings, ct);
                _paths.ValidateStorage(next);
            }
            PersistSettings(next);
            ThemePresentation.Apply(_settings.Theme);
            ApplyLanguage();
            LoadSettingsControls();
            _vm.Status = L.Text("SettingsSaved");
            applied = true;
        }, L.Text("SavingSettings"));
        UpdateApplyBar();
        if (!applied || !updateCheckChanged) return;
        if (!_settings.AutoCheckForUpdates)
        {
            _appUpdateNoticePending = false;
            _appUpdateChecked = false;
            _appRelease = null;
        }
        RefreshAppUpdatePresentation();
        if (_settings.AutoCheckForUpdates) await CheckAppUpdateAsync(automatic: true, notify: false);
    }

    // ANCHOR BACKUP_REMINDER: count starts since the last backup; never open a window on a tray-only start.
    private void CountStartForBackupReminder()
    {
        if (_store is null || _settings.Mappings.Count == 0) return;
        if (_settings.StartsSinceBackup < int.MaxValue) _settings.StartsSinceBackup++;
        try { _store.Save(_settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Status = ex.Message; return; }
        _backupReminderPending = BackupSchedule.IsReminderDue(_settings.StartsSinceBackup, _settings.BackupReminderStarts);
    }

    private async void NotifyBackupReminderIfVisible()
    {
        if (!_backupReminderPending || _exiting || !IsVisible || WindowState == WindowState.Minimized || _vm.IsBusy) return;
        _backupReminderPending = false;
        if (!Ask(L.Text("BackupReminderPrompt", _settings.StartsSinceBackup))) return;
        Tabs.SelectedItem = ToolsTab;
        await CreateBackupAsync();
    }
}
