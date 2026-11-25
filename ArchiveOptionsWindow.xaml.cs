using System.Windows;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class ArchiveOptionsWindow : Window
{
    private readonly bool _export;
    public bool IncludeCredentials => CredentialsBox.IsChecked == true;
    public string Password => PasswordInput.Password;

    public ArchiveOptionsWindow(bool export)
    {
        _export = export;
        InitializeComponent();
        Title = L.Text(export ? "ArchiveExport" : "ArchiveImport");
        Description.Text = L.Text(export ? "ArchiveExportDescription" : "ArchiveImportDescription");
        if (export) Description.Text += "\n\n" + L.Text("ArchiveStrongPassword");
        CredentialsBox.Content = L.Text(export ? "ArchiveIncludeCredentials" : "ArchiveRestoreCredentials");
        CredentialsBox.IsChecked = !export;
        RepeatPanel.Visibility = export ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Content = L.Text(export ? "ArchiveExportButton" : "Import");
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_export && Password != RepeatInput.Password)
        { ErrorText.Text = L.Text("ArchivePasswordMismatch"); return; }
        if (_export && IncludeCredentials && string.IsNullOrWhiteSpace(Password))
        { ErrorText.Text = L.Text("ArchiveCredentialsRequirePassword"); return; }
        DialogResult = true;
    }
}
