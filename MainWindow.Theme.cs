using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR THEME_COMMIT: persist only the appearance preference; no remount, no restart.
    private void ThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettingsControls || !_initialized || _vm.IsBusy || _store is null ||
            ThemeBox.SelectedValue is not AppTheme next || next == _settings.Theme) return;
        AppTheme previous = _settings.Theme;
        try
        {
            ThemePresentation.Apply(next);
            var settings = SettingsStore.Deserialize(SettingsStore.Serialize(_settings));
            settings.Theme = next;
            _store.Save(settings);
            _paths.BindCacheRoot(settings);
            _settings = settings;
            _vm.Status = L.Text("SettingsSaved");
        }
        catch (Exception ex)
        {
            ThemePresentation.Apply(previous);
            RefreshPreferenceChoices();
            AppDialogs.Show(this, ex.Message, L.Text("Rclonewinle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
