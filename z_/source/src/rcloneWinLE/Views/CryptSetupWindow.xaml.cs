using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

public partial class CryptSetupWindow : Window
{
    private readonly RemoteConfigurationService _service;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _busy;
    private bool _closeRequested;
    public string? CreatedRemoteName { get; private set; }

    public CryptSetupWindow(RemoteConfigurationService service, IReadOnlyList<RemoteInfo> remotes)
    {
        InitializeComponent();
        _service = service;
        AccountInput.ItemsSource = remotes.Where(remote => remote.Type == "onedrive").ToArray();
        AccountInput.SelectedIndex = 0;
        Closing += WindowClosing;
        Closed += (_, _) => { PasswordInput.Clear(); ConfirmInput.Clear(); SaltInput.Clear(); _cancellation.Dispose(); };
    }

    private void BrowseTargetClick(object sender, RoutedEventArgs e)
    {
        if (AccountInput.SelectedItem is not RemoteInfo account)
        {
            StatusText.Text = "Bitte zuerst ein OneDrive-Konto auswählen.";
            return;
        }
        var browser = new FolderBrowserWindow(_service, account.Name) { Owner = this };
        if (browser.ShowDialog() == true) TargetInput.Text = browser.SelectedPath;
    }

    private void FilenameModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DirectoryEncryptionInput is null) return; // XAML sets SelectedIndex before later fields are created.
        var off = (FileNameInput.SelectedItem as ComboBoxItem)?.Tag as string == "off";
        DirectoryEncryptionInput.IsEnabled = !off;
        if (off) DirectoryEncryptionInput.IsChecked = false;
    }

    private async void CreateClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var name = NameInput.Text.Trim();
        try
        {
            if (AccountInput.SelectedItem is not RemoteInfo account)
                throw new InvalidOperationException("Bitte zuerst ein OneDrive-Konto einrichten und auswählen.");
            RemoteConfigurationService.ValidateNewName(name);
            if (PasswordInput.Password != ConfirmInput.Password)
                throw new InvalidOperationException("Die beiden Crypt-Passwörter stimmen nicht überein.");
            SetBusy(true);
            StatusText.Text = "Zielordner wird geprüft und Crypt-Profil wird eingerichtet…";
            var filenameMode = (FileNameInput.SelectedItem as ComboBoxItem)?.Tag as string ?? "standard";
            var remote = await _service.CreateCryptAsync(name, account.Name, TargetInput.Text, PasswordInput.Password,
                SaltInput.Password, filenameMode, DirectoryEncryptionInput.IsChecked == true, _cancellation.Token);
            CreatedRemoteName = remote.Name;
        }
        catch (OperationCanceledException) { StatusText.Text = "Einrichtung abgebrochen."; await CleanupAsync(name); }
        catch (Exception error) { StatusText.Text = error.Message; await CleanupAsync(name); }
        finally
        {
            SetBusy(false);
            if (CreatedRemoteName is not null) DialogResult = true;
            else if (_closeRequested) Close();
        }
    }

    private async Task CleanupAsync(string name)
    {
        try { await _service.CancelNewRemoteAsync(name); }
        catch (Exception error) { StatusText.Text += "\n" + error.Message; }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        FormPanel.IsEnabled = CreateButton.IsEnabled = !busy;
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        if (_busy) { _closeRequested = true; _cancellation.Cancel(); }
        else Close();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_busy) { e.Cancel = true; _closeRequested = true; _cancellation.Cancel(); }
    }
}
