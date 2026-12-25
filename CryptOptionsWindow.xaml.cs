using RcloneWinLE.Core;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

public partial class CryptOptionsWindow : Window
{
    private readonly RemoteConfigurationService _service;
    private readonly ConfigSecrets _secrets;
    private readonly string _profileName;
    private readonly CancellationTokenSource _cancellation = new();
    private CryptProfileOptions? _original;
    private bool _busy;

    private readonly Func<bool> _mayModify;

    public CryptOptionsWindow(RemoteConfigurationService service, ConfigSecrets secrets, string profileName, Func<bool> mayModify)
    {
        _service = service;
        _secrets = secrets;
        _profileName = profileName;
        _mayModify = mayModify;
        InitializeComponent();
        ProfileValue.Text = profileName;
        Loaded += WindowLoaded;
        Closing += WindowClosing;
        Closed += (_, _) => _cancellation.Dispose();
    }

    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            _original = await _service.GetCryptOptionsAsync(_profileName, _cancellation.Token);
            TargetValue.Text = _original.Remote;
            for (int i = 0; i < FilenameMode.Items.Count; i++)
                if ((FilenameMode.Items[i] as ComboBoxItem)?.Tag as string == _original.FilenameEncryption)
                { FilenameMode.SelectedIndex = i; break; }
            DirectoryMode.IsChecked = _original.DirectoryNameEncryption;
            DefaultNotice.Text = (_original.ExplicitFilenameMode ? "" : L.Text("FilenameModeNotSetRcloneDefaultStandard")) +
                (_original.ExplicitDirectoryMode ? "" : L.Text("DirectoryModeNotSetRcloneDefaultTrue"));
        }
        catch (OperationCanceledException) { StatusText.Text = L.Text("Canceled"); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SetBusy(false); SaveButton.IsEnabled = _original is not null; }
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _original is null) return;
        string mode = (FilenameMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        bool directories = DirectoryMode.IsChecked == true;
        if (mode == _original.FilenameEncryption && directories == _original.DirectoryNameEncryption)
        {
            StatusText.Text = L.Text("NoChangesRequired");
            return;
        }
        if (AppDialogs.Show(this,
            L.Text("ProfileNfilenamesNencryptDirectoryNamesNN", _profileName, _original.FilenameEncryption, mode, _original.DirectoryNameEncryption, directories) +
            L.Text("OnlyTheTwoCryptSettingsAreChangedA"),
            L.Text("ChangeCryptSettings"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!_mayModify()) return;
        SetBusy(true);
        string? backup = null;
        try
        {
            // Backup before any mutating Rclone command; never change the original Linux config.
            backup = _secrets.CreateImportBackup();
            await _service.UpdateCryptOptionsAsync(_profileName, mode, directories, _cancellation.Token);
            DialogResult = true;
        }
        catch (OperationCanceledException) { StatusText.Text = L.Text("CanceledCheckTheConfigurationBackup"); }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message + (backup is null ? "" : L.Text("BackupLocation", backup));
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        FormPanel.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy && _original is not null;
        CancelButton.IsEnabled = !busy;
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Close();

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_busy) e.Cancel = true;
    }
}
