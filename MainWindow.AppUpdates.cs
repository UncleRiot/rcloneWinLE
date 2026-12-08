using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class MainWindow
{
    private AppRelease? _appRelease;
    private bool _appUpdateChecking, _appUpdateChecked, _appUpdateFailed, _appUpdateNoticePending;

    // ANCHOR APP_UPDATE_PREFERENCE: persist only this flag; wizard and archive use the same AppSettings.
    private async void AppAutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettingsControls || !_initialized || _store is null || _vm.IsBusy) return;
        try
        {
            var next = SettingsStore.Deserialize(SettingsStore.Serialize(_settings));
            next.AutoCheckForUpdates = AppAutoUpdateBox.IsChecked == true;
            _store.Save(next);
            _paths.BindCacheRoot(next);
            _settings = next;
            _vm.Status = L.Text("SettingsSaved");
        }
        catch (Exception ex)
        {
            AppAutoUpdateBox.IsChecked = _settings.AutoCheckForUpdates;
            AppDialogs.Show(this, ex.Message, L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (!_settings.AutoCheckForUpdates)
        {
            _appUpdateNoticePending = false;
            _appUpdateChecked = false;
            _appRelease = null;
        }
        RefreshAppUpdatePresentation();
        if (_settings.AutoCheckForUpdates) await CheckAppUpdateAsync(automatic: true, notify: false);
    }

    // ANCHOR ABOUT_LAYOUT: only react to the settings tab selection, not routed child selections.
    private async void SettingsSections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || !ReferenceEquals(e.OriginalSource, SettingsSections) ||
            !e.AddedItems.Contains(AboutTab) || _vm.IsBusy || !_settings.AutoCheckForUpdates) return;
        await CheckAppUpdateAsync(automatic: true, notify: false);
    }

    private async void AppCheckUpdate_Click(object sender, RoutedEventArgs e) =>
        await CheckAppUpdateAsync(automatic: false, notify: false);

    private async Task CheckAppUpdateAsync(bool automatic, bool notify)
    {
        if (_exiting || _appUpdateChecking || (automatic && !_settings.AutoCheckForUpdates)) return;
        _appUpdateChecking = true;
        _appUpdateFailed = false;
        RefreshAppUpdatePresentation();
        try
        {
            AppRelease? release = await AppReleaseService.CheckAsync();
            if (_exiting || (automatic && !_settings.AutoCheckForUpdates)) return;
            _appRelease = release;
            _appUpdateChecked = true;
            _appUpdateNoticePending = notify && release?.IsNewer == true;
        }
        catch (Exception)
        {
            if (!_exiting && (!automatic || _settings.AutoCheckForUpdates))
            {
                _appUpdateFailed = true;
                _appUpdateChecked = true;
                _appRelease = null;
                _appUpdateNoticePending = false;
            }
        }
        finally
        {
            _appUpdateChecking = false;
            if (!_exiting) RefreshAppUpdatePresentation();
        }
        NotifyAppUpdateIfVisible();
    }

    private void RefreshAppUpdatePresentation()
    {
        AppAutoUpdateBox.IsChecked = _settings.AutoCheckForUpdates;
        AppCheckUpdateButton.IsEnabled = !_appUpdateChecking;
        AppReleaseButton.Visibility = !_appUpdateChecking && _appRelease?.IsNewer == true ? Visibility.Visible : Visibility.Collapsed;
        AppUpdateText.Text = _appUpdateChecking ? L.Text("AppUpdateChecking") :
            !_appUpdateChecked ? L.Text(_settings.AutoCheckForUpdates ? "AppUpdateNotChecked" : "AppUpdateDisabled") :
            _appUpdateFailed ? L.Text("AppUpdateFailed") :
            _appRelease is null ? L.Text("AppUpdateNoRelease") :
            _appRelease.IsNewer ? L.Text("AppUpdateAvailable", _appRelease.Version) : L.Text("AppUpdateCurrent");
    }

    // ANCHOR APP_UPDATE_NOTICE: never open a window on a tray-only start. Show once when visible.
    private void NotifyAppUpdateIfVisible()
    {
        if (!_appUpdateNoticePending || _exiting || !_settings.AutoCheckForUpdates || !IsVisible || WindowState == WindowState.Minimized || _vm.IsBusy || _appRelease is not { IsNewer: true } release) return;
        _appUpdateNoticePending = false;
        string notes = release.Notes.Trim();
        if (notes.Length > 3500) notes = notes[..3500] + "…";
        string message = L.Text("AppUpdatePrompt", release.Version);
        if (notes.Length > 0) message += Environment.NewLine + Environment.NewLine + notes;
        if (AppDialogs.Show(this, message, L.Text("AppUpdates"), MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) == MessageBoxResult.Yes)
            OpenLink(release.Url);
    }

    private void AppRelease_Click(object sender, RoutedEventArgs e) => OpenLink(_appRelease?.Url ?? AppIdentity.ReleasesUrl);
    private void AppGitHub_Click(object sender, RoutedEventArgs e) => OpenLink(AppIdentity.RepositoryUrl);
    private void AppHelp_Click(object sender, RoutedEventArgs e) => OpenLink(AppIdentity.IssuesUrl);
    private void AppSupport_Click(object sender, RoutedEventArgs e) => OpenLink(AppIdentity.SupportUrl);
}
