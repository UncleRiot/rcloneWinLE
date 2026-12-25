using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

public partial class MappingEditorWindow : Window
{
    private readonly IReadOnlyList<RemoteInfo> _remotes;
    private readonly IReadOnlyList<DriveMapping> _mappings;
    private readonly RemoteConfigurationService _service;
    private readonly DriveMapping _original;
    private bool _initialized;
    private readonly bool _viewOnly;
    public DriveMapping? Result { get; private set; }

    public MappingEditorWindow(DriveMapping mapping, IReadOnlyList<DriveMapping> mappings,
        IReadOnlyList<RemoteInfo> remotes, RemoteConfigurationService service, bool viewOnly = false)
    {
        _viewOnly = viewOnly;
        _original = mapping.Copy(); _mappings = mappings; _remotes = remotes; _service = service;
        InitializeComponent();
        NameBox.Text = mapping.Name;
        LetterBox.ItemsSource = Enumerable.Range('A', 26).Select(x => ((char)x).ToString()).ToArray();
        LetterBox.SelectedItem = mapping.DriveLetter;
        CryptBox.IsChecked = remotes.FirstOrDefault(x => x.Name == mapping.RemoteName)?.IsCrypt == true;
        RemotePathBox.Text = mapping.RemotePath;
        NetworkModeBox.IsChecked = mapping.NetworkMode;
        ReadOnlyBox.IsChecked = mapping.ReadOnly; AutoConnectBox.IsChecked = mapping.AutoConnect; ReconnectBox.IsChecked = mapping.AutoReconnect;
        _initialized = true;
        FillRemotes(mapping.RemoteName);
        if (viewOnly)
        {
            MappingModeHint.Text = L.Text("MappingConnectedReadOnly");
            AdvancedSettings.IsExpanded = true;
            // Disable editable controls, not their Expander or ScrollViewer.
            foreach (var field in new System.Windows.Controls.Control[] { NameBox, LetterBox, CryptBox, RemoteBox, RemotePathBox, NetworkModeBox, ReadOnlyBox, AutoConnectBox, ReconnectBox })
                field.IsEnabled = false;
            RemotePathPanel.IsEnabled = false;
            SaveButton.Visibility = Visibility.Collapsed;
        }
    }

    private void FillRemotes(string? selected = null)
    {
        bool crypt = CryptBox.IsChecked == true;
        RemoteInfo[] available = _remotes.Where(x => x.IsCrypt == crypt && MappingValidation.IsOneDrive(x, _remotes)).ToArray();
        if (_viewOnly && !available.Any(r => r.Name == _original.RemoteName))
            available = [.. available, new RemoteInfo(_original.RemoteName, crypt ? "crypt" : "unknown")];
        RemoteBox.ItemsSource = available;
        RemoteBox.SelectedItem = available.FirstOrDefault(x => x.Name == selected) ?? available.FirstOrDefault();
        if (available.Length == 0) TargetText.Text = crypt ? L.Text("CreateOrImportACryptProfileUnderAccounts") : L.Text("SetUpOrImportAOnedriveAccountFirst");
    }

    private void Encryption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized) return;
        RemotePathBox.Clear(); FillRemotes();
    }
    private void Remote_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized) return;
        if (RemoteBox.SelectedItem is RemoteInfo remote)
            TargetText.Text = remote.IsCrypt ? L.Text("CryptDestinationNtheSelectedFolderIsDisplayedDecrypted", remote.Target) : L.Text("LeaveEmptyToMountTheRootOfThis");
    }
    private void Root_Click(object sender, RoutedEventArgs e) => RemotePathBox.Clear();

    private void BrowseRemote_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteBox.SelectedItem is not RemoteInfo remote) return;
        FolderBrowserWindow dialog = new(_service, remote.Name, RemotePathBox.Text) { Owner = this };
        if (dialog.ShowDialog() == true) RemotePathBox.Text = dialog.SelectedPath;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_viewOnly) return;
        DriveMapping mapping = _original.Copy();
        mapping.Name = NameBox.Text.Trim(); mapping.DriveLetter = (LetterBox.SelectedItem as string ?? "").ToUpperInvariant();
        mapping.RemoteName = (RemoteBox.SelectedItem as RemoteInfo)?.Name ?? "";
        mapping.RemotePath = DriveMapping.NormalizeRemotePath(RemotePathBox.Text.Trim());
        mapping.NetworkMode = NetworkModeBox.IsChecked == true;
        mapping.ReadOnly = ReadOnlyBox.IsChecked == true; mapping.AutoConnect = AutoConnectBox.IsChecked == true; mapping.AutoReconnect = ReconnectBox.IsChecked == true;
        List<string> errors = [.. MappingValidation.Validate(mapping, _mappings, _remotes)];
        if (DriveInfo.GetDrives().Any(x => x.Name.StartsWith(mapping.MountPoint, StringComparison.OrdinalIgnoreCase)))
            errors.Add(L.Text("TheDriveLetterIsAlreadyUsedByWindows"));
        if (errors.Count > 0) { ErrorText.Text = string.Join(Environment.NewLine, errors); return; }
        Result = mapping; DialogResult = true;
    }
}
