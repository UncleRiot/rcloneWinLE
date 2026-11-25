using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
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
    public DriveMapping? Result { get; private set; }

    public MappingEditorWindow(DriveMapping mapping, IReadOnlyList<DriveMapping> mappings,
        IReadOnlyList<RemoteInfo> remotes, RemoteConfigurationService service)
    {
        _original = mapping.Copy(); _mappings = mappings; _remotes = remotes; _service = service;
        InitializeComponent();
        NameBox.Text = mapping.Name;
        LetterBox.ItemsSource = Enumerable.Range('A', 26).Select(x => ((char)x).ToString()).ToArray();
        LetterBox.SelectedItem = mapping.DriveLetter;
        CryptBox.IsChecked = remotes.FirstOrDefault(x => x.Name == mapping.RemoteName)?.IsCrypt == true;
        RemotePathBox.Text = mapping.RemotePath;
        CacheBox.ItemsSource = new[] { "Aus", "Minimal", "Writes", "Full" };
        CacheBox.SelectedIndex = (int)mapping.CacheMode;
        CachePathBox.Text = mapping.CacheDirectory;
        CacheSizeBox.Text = mapping.CacheMaxSizeGiB.ToString(CultureInfo.InvariantCulture);
        CacheAgeBox.Text = mapping.CacheMaxAgeHours.ToString(CultureInfo.InvariantCulture);
        NetworkModeBox.IsChecked = mapping.NetworkMode;
        ReadOnlyBox.IsChecked = mapping.ReadOnly; AutoConnectBox.IsChecked = mapping.AutoConnect; ReconnectBox.IsChecked = mapping.AutoReconnect;
        _initialized = true;
        FillRemotes(mapping.RemoteName); UpdateCache();
    }

    private void FillRemotes(string? selected = null)
    {
        bool crypt = CryptBox.IsChecked == true;
        RemoteInfo[] available = _remotes.Where(x => x.IsCrypt == crypt && MappingValidation.IsOneDrive(x, _remotes)).ToArray();
        RemoteBox.ItemsSource = available;
        RemoteBox.SelectedItem = available.FirstOrDefault(x => x.Name == selected) ?? available.FirstOrDefault();
        if (available.Length == 0) TargetText.Text = crypt ? "Zuerst unter Konten & Crypt ein Crypt-Profil erstellen oder importieren." : "Zuerst ein OneDrive-Konto einrichten oder importieren.";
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
            TargetText.Text = remote.IsCrypt ? $"Crypt-Ziel: {remote.Target}\nDer ausgewählte Ordner wird entschlüsselt angezeigt. Der Schalter konvertiert keine vorhandenen Daten." : "Leer lassen, um die Wurzel dieses OneDrive-Kontos einzubinden.";
    }
    private void Cache_Changed(object sender, SelectionChangedEventArgs e) { if (_initialized) UpdateCache(); }
    private void UpdateCache()
    {
        bool enabled = CacheBox.SelectedIndex > 0;
        CachePathPanel.IsEnabled = enabled; CacheLimitsPanel.IsEnabled = enabled;
        CacheHelp.Text = enabled
            ? "OneDrive: Rclone empfiehlt Writes oder Full statt Minimal. Pro Laufwerk eigener Cache-Unterordner; Größe ist Zielwert. Crypt-Dateien liegen dort im Klartext."
            : "Kein lokaler VFS-Dateicache. Arbeitsspeicher und Metadaten bleiben nötig; manche Programme benötigen für Schreibzugriffe den Modus Writes oder Full.";
    }

    private void Root_Click(object sender, RoutedEventArgs e) => RemotePathBox.Clear();

    private void BrowseRemote_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteBox.SelectedItem is not RemoteInfo remote) return;
        FolderBrowserWindow dialog = new(_service, remote.Name, RemotePathBox.Text) { Owner = this };
        if (dialog.ShowDialog() == true) RemotePathBox.Text = dialog.SelectedPath;
    }

    private void BrowseCache_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog dialog = new() { Title = "Lokalen Cache-Ordner auswählen" };
        if (dialog.ShowDialog(this) == true) CachePathBox.Text = dialog.FolderName;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        DriveMapping mapping = _original.Copy();
        mapping.Name = NameBox.Text.Trim(); mapping.DriveLetter = (LetterBox.SelectedItem as string ?? "").ToUpperInvariant();
        mapping.RemoteName = (RemoteBox.SelectedItem as RemoteInfo)?.Name ?? "";
        mapping.RemotePath = DriveMapping.NormalizeRemotePath(RemotePathBox.Text.Trim());
        mapping.CacheMode = (VfsCacheMode)CacheBox.SelectedIndex; mapping.CacheDirectory = CachePathBox.Text.Trim();
        mapping.NetworkMode = NetworkModeBox.IsChecked == true;
        mapping.ReadOnly = ReadOnlyBox.IsChecked == true; mapping.AutoConnect = AutoConnectBox.IsChecked == true; mapping.AutoReconnect = ReconnectBox.IsChecked == true;
        if (mapping.CacheMode != VfsCacheMode.Off)
        {
            if (!int.TryParse(CacheSizeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int size) ||
                !int.TryParse(CacheAgeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int age))
            { ErrorText.Text = "Cache-Größe und Alter müssen ganze Zahlen sein."; return; }
            mapping.CacheMaxSizeGiB = size; mapping.CacheMaxAgeHours = age;
        }
        List<string> errors = [.. MappingValidation.Validate(mapping, _mappings, _remotes)];
        if (mapping.CacheMode != VfsCacheMode.Off && Path.IsPathFullyQualified(mapping.CacheDirectory))
        {
            try
            {
                string? root = Path.GetPathRoot(mapping.CacheDirectory);
                if (root is null || new DriveInfo(root).DriveType != DriveType.Fixed)
                    errors.Add("Der Cache benötigt einen lokalen, festen Datenträger.");
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            { errors.Add("Der lokale Cache-Datenträger konnte nicht geprüft werden."); }
        }
        if (DriveInfo.GetDrives().Any(x => x.Name.StartsWith(mapping.MountPoint, StringComparison.OrdinalIgnoreCase)))
            errors.Add("Der Laufwerksbuchstabe wird bereits von Windows verwendet.");
        if (errors.Count > 0) { ErrorText.Text = string.Join(Environment.NewLine, errors); return; }
        Result = mapping; DialogResult = true;
    }
}
