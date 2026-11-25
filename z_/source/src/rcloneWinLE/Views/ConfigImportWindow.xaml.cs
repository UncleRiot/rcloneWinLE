using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

public partial class ConfigImportWindow : Window
{
    private readonly RemoteConfigurationService _service;
    private readonly Action<string?> _persistPassword;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _busy;
    private bool _closeWhenReady;
    public bool Imported { get; private set; }

    public ConfigImportWindow(RemoteConfigurationService service, Action<string?> persistPassword)
    {
        InitializeComponent();
        _service = service;
        _persistPassword = persistPassword;
        Closing += WindowClosing;
        Closed += (_, _) => _cancellation.Dispose();
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "rclone.conf auswählen", Filter = "Rclone-Konfiguration (*.conf)|*.conf|Alle Dateien (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) FilePathBox.Text = dialog.FileName;
    }

    private async void ImportClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        StatusText.Text = "Konfiguration wird geprüft…";
        try
        {
            await _service.ImportAsync(FilePathBox.Text.Trim(), PasswordInput.Password, _persistPassword, _cancellation.Token);
            PasswordInput.Clear();
            Imported = true;
            _closeWhenReady = true;
        }
        catch (OperationCanceledException) { StatusText.Text = "Import abgebrochen."; }
        catch (Exception error) { StatusText.Text = error.Message; }
        finally
        {
            SetBusy(false);
            if (_closeWhenReady) DialogResult = Imported;
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ImportButton.IsEnabled = BrowseButton.IsEnabled = FilePathBox.IsEnabled = PasswordInput.IsEnabled = !busy;
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        if (_busy) { _closeWhenReady = true; _cancellation.Cancel(); }
        else Close();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_busy) { e.Cancel = true; _closeWhenReady = true; _cancellation.Cancel(); }
    }
}
