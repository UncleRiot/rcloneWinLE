using System.Windows;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class ArchiveOptionsWindow : Window
{
    private readonly bool _export;
    public string Password => PasswordInput.Password;

    // ANCHOR BACKUP_PASSWORD: a new backup always contains everything and requires a password.
    // Restore accepts an empty password for older settings-only archives.
    public ArchiveOptionsWindow(bool export)
    {
        _export = export;
        InitializeComponent();
        Title = L.Text(export ? "ArchiveExport" : "ArchiveImport");
        Description.Text = L.Text(export ? "ArchiveExportDescription" : "ArchiveImportDescription");
        if (export) Description.Text += "\n\n" + L.Text("ArchiveStrongPassword");
        RepeatPanel.Visibility = export ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Content = L.Text(export ? "ArchiveExportButton" : "Import");
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_export && string.IsNullOrWhiteSpace(Password))
        { ErrorText.Text = L.Text("ArchiveCredentialsRequirePassword"); return; }
        if (_export && Password != RepeatInput.Password)
        { ErrorText.Text = L.Text("ArchivePasswordMismatch"); return; }
        DialogResult = true;
    }
}
