using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PortableThemes.Core;
using PortableThemes.Wpf;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR VISUAL_THEME_HOST: one optional scene in the main window. The Fluent
    // palette remains authoritative for controls; the backdrop is muted beneath them.
    // No theme renderer is created in the Default or high-contrast modes.
    private ThemeBackdropElement? _visualBackdrop;
    private const double VisualBackdropOpacity = 0.35;
    private const int VisualThemeFps = 20;

    private void InitializeVisualThemes()
    {
        SystemParameters.StaticPropertyChanged += VisualSystemPreferenceChanged;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= VisualSystemPreferenceChanged;
            RemoveVisualBackdrop();
        };
    }

    private void VisualSystemPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.HighContrast) &&
            e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_initialized || _exiting) return;
            TryPreviewVisualTheme();
        });
    }

    private void RefreshVisualThemeControls()
    {
        bool previousGuard = _loadingSettingsControls;
        _loadingSettingsControls = true;
        try
        {
            var choices = ThemePresentation.VisualChoices(_paths);
            VisualThemeBox.ItemsSource = choices;
            VisualThemeBox.SelectedValue = choices.FirstOrDefault(x =>
                x.Id.Equals(_settings.VisualThemeId, StringComparison.OrdinalIgnoreCase))?.Id ?? ThemeCatalog.DefaultId;
            VisualThemeMotionBox.IsChecked = _settings.VisualThemeReducedMotion;
            ApplyVisualTheme((string?)VisualThemeBox.SelectedValue ?? ThemeCatalog.DefaultId, _settings.VisualThemeReducedMotion);
            if (!string.Equals((string?)VisualThemeBox.SelectedValue, _settings.VisualThemeId, StringComparison.OrdinalIgnoreCase))
                _vm.Status = L.Text("VisualThemeMissing");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            RemoveVisualBackdrop();
            _vm.Status = L.Text("VisualThemeInvalid");
        }
        finally { _loadingSettingsControls = previousGuard; UpdateVisualThemeButtons(); }
    }

    private void ApplyVisualTheme(string id, bool reducedMotion)
    {
        var definition = ThemePresentation.Catalog(_paths).Load(id);
        if (definition.IsDefault || SystemParameters.HighContrast)
        {
            RemoveVisualBackdrop();
            return;
        }
        var options = new ThemeOptions(ReducedMotion: reducedMotion || !SystemParameters.ClientAreaAnimation,
            TargetFps: VisualThemeFps, PauseWhenInactive: true);
        if (_visualBackdrop is null)
        {
            _visualBackdrop = new ThemeBackdropElement(definition, options)
            {
                Opacity = VisualBackdropOpacity,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                Focusable = false
            };
            VisualThemeHost.Children.Insert(0, _visualBackdrop);
        }
        else
        {
            if (!_visualBackdrop.Session.Definition.Id.Equals(definition.Id, StringComparison.OrdinalIgnoreCase))
                _visualBackdrop.Apply(definition);
            if (_visualBackdrop.Session.Options != options) _visualBackdrop.Configure(options);
        }
        // Navigation panels and empty drive-list space reveal the muted backdrop. Native input,
        // list rows, data grids, menus and modal dialogs retain their normal Fluent styles.
        Tabs.Background = Brushes.Transparent;
        MappingGrid.Background = Brushes.Transparent;
        SettingsSections.Background = Brushes.Transparent;
    }

    private void RemoveVisualBackdrop()
    {
        if (_visualBackdrop is not null)
        {
            VisualThemeHost.Children.Remove(_visualBackdrop);
            _visualBackdrop.Dispose();
            _visualBackdrop = null;
        }
        Tabs.SetResourceReference(Control.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
        MappingGrid.ClearValue(Control.BackgroundProperty);
        SettingsSections.SetResourceReference(Control.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
    }

    private bool HasVisualThemeDraft => VisualThemeBox.SelectedValue is string id &&
        (!id.Equals(_settings.VisualThemeId, StringComparison.OrdinalIgnoreCase) ||
         (VisualThemeMotionBox.IsChecked == true) != _settings.VisualThemeReducedMotion);

    private void UpdateVisualThemeButtons()
    {
        VisualThemeSaveButton.IsEnabled = HasVisualThemeDraft;
        VisualThemeCancelButton.IsEnabled = HasVisualThemeDraft;
    }

    private void VisualThemePreviewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingSettingsControls && _initialized && !_vm.IsBusy) TryPreviewVisualTheme();
    }

    private void VisualThemeMotion_Click(object sender, RoutedEventArgs e)
    {
        if (!_loadingSettingsControls && _initialized && !_vm.IsBusy) TryPreviewVisualTheme();
    }

    private void TryPreviewVisualTheme()
    {
        if (VisualThemeBox.SelectedValue is not string id) return;
        try { ApplyVisualTheme(id, VisualThemeMotionBox.IsChecked == true); UpdateVisualThemeButtons(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            RefreshVisualThemeControls();
            _vm.Status = L.Text("VisualThemeInvalid");
        }
    }

    private void ImportVisualTheme_Click(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _vm.IsBusy) return;
        string? path = AppPathPicker.OpenFile(this, L.Text("VisualThemeImport"), L.Text("VisualThemeFilter"));
        if (path is null) return;
        try
        {
            var imported = ThemePresentation.Catalog(_paths).Import(path);
            // Import registers a preset, but does not select or persist it.
            // Show it as a local preview; only Save changes the selected ID.
            bool motion = VisualThemeMotionBox.IsChecked == true;
            _loadingSettingsControls = true;
            try
            {
                VisualThemeBox.ItemsSource = ThemePresentation.VisualChoices(_paths);
                VisualThemeBox.SelectedValue = imported.Id;
                VisualThemeMotionBox.IsChecked = motion;
            }
            finally { _loadingSettingsControls = false; }
            TryPreviewVisualTheme();
            _vm.Status = L.Text("VisualThemeImported");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            AppDialogs.Show(this, L.Text("VisualThemeInvalid"), L.Text("VisualThemeImport"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ANCHOR VISUAL_THEME_COMMIT: drafts never change the persisted selection;
    // save/cancel use the same settings store as the ordinary appearance preference.
    private void SaveVisualTheme_Click(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _vm.IsBusy || _store is null || VisualThemeBox.SelectedValue is not string id) return;
        try
        {
            var next = SettingsStore.Deserialize(SettingsStore.Serialize(_settings));
            next.VisualThemeId = id;
            next.VisualThemeReducedMotion = VisualThemeMotionBox.IsChecked == true;
            _store.Save(next);
            _paths.BindCacheRoot(next);
            _settings = next;
            UpdateVisualThemeButtons();
            _vm.Status = L.Text("SettingsSaved");
        }
        catch (Exception ex)
        {
            RefreshVisualThemeControls();
            AppDialogs.Show(this, ex.Message, L.Text("VisualTheme"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CancelVisualTheme_Click(object sender, RoutedEventArgs e) => RefreshVisualThemeControls();
}
