using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

public partial class FolderBrowserWindow : Window
{
    private readonly RemoteConfigurationService _service;
    private readonly string _remoteName;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _busy;
    private bool _closed;
    private string _currentPath = "";
    public string SelectedPath { get; private set; } = "";

    public FolderBrowserWindow(RemoteConfigurationService service, string remoteName, string initialPath = "")
    {
        InitializeComponent();
        _service = service;
        _remoteName = remoteName;
        HeadingText.Text = $"Ordner in {remoteName}";
        PathBox.Text = initialPath;
        Loaded += async (_, _) => await LoadAsync(initialPath);
        Closed += (_, _) => { _closed = true; _cancellation.Cancel(); if (!_busy) _cancellation.Dispose(); };
    }

    private async Task LoadAsync(string path)
    {
        if (_busy || _closed) return;
        _busy = true;
        SetControls(false);
        StatusText.Text = "Ordner werden geladen…";
        try
        {
            var normalized = RemoteConfigurationService.NormalizePath(path);
            var folders = await _service.ListFoldersAsync(_remoteName, normalized, _cancellation.Token);
            if (_closed) return;
            _currentPath = normalized;
            PathBox.Text = normalized.Length == 0 ? "/" : "/" + normalized;
            FoldersList.ItemsSource = folders;
            StatusText.Text = folders.Count == 0 ? "Keine Unterordner. Du kannst den aktuellen Ordner auswählen." : "Doppelklick oder Eingabetaste öffnet einen Unterordner.";
            SelectButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { if (!_closed) StatusText.Text = "Laden abgebrochen."; }
        catch (Exception error) { if (!_closed) { StatusText.Text = error.Message; SelectButton.IsEnabled = false; } }
        finally
        {
            _busy = false;
            if (_closed) _cancellation.Dispose();
            else
            {
                ParentButton.IsEnabled = _currentPath.Length > 0;
                GoButton.IsEnabled = PathBox.IsEnabled = FoldersList.IsEnabled = true;
            }
        }
    }

    private void SetControls(bool enabled) => ParentButton.IsEnabled = GoButton.IsEnabled = PathBox.IsEnabled = FoldersList.IsEnabled = SelectButton.IsEnabled = enabled;
    private async void GoClick(object sender, RoutedEventArgs e) => await LoadAsync(PathBox.Text);
    private async void ParentClick(object sender, RoutedEventArgs e)
    {
        var separator = _currentPath.LastIndexOf('/');
        await LoadAsync(separator < 0 ? "" : _currentPath[..separator]);
    }
    private async void FolderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FoldersList.SelectedItem is FolderEntry folder) await LoadAsync(folder.Path);
    }
    private async void FolderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FoldersList.SelectedItem is FolderEntry folder) { e.Handled = true; await LoadAsync(folder.Path); }
    }
    private async void PathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await LoadAsync(PathBox.Text); }
    }
    private void SelectClick(object sender, RoutedEventArgs e)
    {
        SelectedPath = _currentPath;
        DialogResult = true;
    }

    private void PathTextChanged(object sender, TextChangedEventArgs e)
    {
        if (SelectButton is null) return; // The path textbox is initialized before the footer.
        try { SelectButton.IsEnabled = !_busy && RemoteConfigurationService.NormalizePath(PathBox.Text) == _currentPath; }
        catch (ArgumentException) { SelectButton.IsEnabled = false; }
    }
}
