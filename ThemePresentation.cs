using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Controls;
using RcloneWinLE.Core;

namespace RcloneWinLE;

// ANCHOR THEME_PRESENTATION: WPF owns the live system palette and theme notifications.
// AppSettings.Theme stores only the user's preference, not the resolved system theme.
internal static class ThemePresentation
{
    // ANCHOR VISUAL_THEME_CATALOG: use fixed portable themes/ instead of LocalAppData.
    public static PortableThemes.Core.ThemeCatalog Catalog(RcloneWinLE.Services.AppPaths paths) =>
        new("rcloneWinLE", paths.ThemeDirectory);

    public static IReadOnlyList<PortableThemes.Core.ThemeOption> VisualChoices(RcloneWinLE.Services.AppPaths paths) =>
        Catalog(paths).List().Select(option => option.Id.Equals(PortableThemes.Core.ThemeCatalog.DefaultId, StringComparison.OrdinalIgnoreCase)
            ? option with { DisplayName = L.Text("VisualThemeDefault") } : option).ToArray();

    public static string DisplayName(AppTheme mode) => L.Text(mode switch
    {
        AppTheme.Light => "ThemeLight",
        AppTheme.Dark => "ThemeDark",
        _ => "ThemeAuto"
    });

    public static IReadOnlyList<ThemeChoice> Choices() => Enum.GetValues<AppTheme>()
        .Select(mode => new ThemeChoice(mode, DisplayName(mode))).ToArray();

    public static void Apply(AppTheme mode)
    {
        // ThemeMode is the documented .NET 10 WPF Fluent API, currently experimental.
#pragma warning disable WPF0001
        var theme = mode switch
        {
            AppTheme.Light => ThemeMode.Light,
            AppTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };
        if (Application.Current.ThemeMode != theme)
            Application.Current.ThemeMode = theme;
#pragma warning restore WPF0001
        // Reassert after Fluent has processed the theme change.
        Application.Current.Dispatcher.InvokeAsync(RefreshTitleBars, DispatcherPriority.Loaded);
    }

    // ANCHOR TITLE_BAR_POLICY: all application-owned WPF windows use native DWM
    // captions, independent of the content theme. Native shell dialogs remain OS-owned.
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const uint CaptionColor = 0x00303030; // COLORREF: #303030
    private const uint CaptionTextColor = 0x00FFFFFF;
    private const uint SystemDefaultColor = 0xFFFFFFFF;

    public static void InstallTitleBarPolicy()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnWindowLoaded));
        SystemParameters.StaticPropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SystemParameters.HighContrast))
                Application.Current.Dispatcher.InvokeAsync(RefreshTitleBars, DispatcherPriority.Loaded);
        };
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !ReferenceEquals(e.OriginalSource, window)) return;
        window.Activated -= OnWindowActivated;
        window.Activated += OnWindowActivated;
        ApplyTitleBar(window);
    }

    private static void OnWindowActivated(object? sender, EventArgs e)
    {
        if (sender is Window window) ApplyTitleBar(window);
    }

    private static void RefreshTitleBars()
    {
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
    }

    private static void ApplyTitleBar(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        // Keep Windows accessibility contrast themes authoritative.
        uint caption = SystemParameters.HighContrast ? SystemDefaultColor : CaptionColor;
        uint text = SystemParameters.HighContrast ? SystemDefaultColor : CaptionTextColor;
        // Unsupported DWM attributes leave the native frame intact; do not prevent opening a window.
        _ = DwmSetWindowAttribute(handle, DwmCaptionColor, ref caption, sizeof(uint));
        _ = DwmSetWindowAttribute(handle, DwmTextColor, ref text, sizeof(uint));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);

    // Compose existing compact layout metrics with the framework's actual control templates.
    // The Fluent templates resolve their colors dynamically; do not load another theme dictionary.
    public static void InstallCompactStyles(Application app)
    {
        Type[] types = [typeof(Window), typeof(Button), typeof(TextBox), typeof(PasswordBox),
            typeof(ComboBox), typeof(CheckBox), typeof(TextBlock), typeof(DataGrid), typeof(TabItem)];
        foreach (Type type in types)
        {
            var metrics = (Style)app.Resources["Compact" + type.Name];
            var style = WithMetrics(type, app.TryFindResource(type) as Style, metrics);
            // ANCHOR TABLE_STYLE_WIRING: the native DataGrid style brings its own RowStyle, CellStyle and
            // RowBackground, which win over implicit styles. So they are replaced on the grid itself,
            // before the style gets sealed.
            if (type == typeof(DataGrid))
            {
                style.Setters.Add(new Setter(DataGrid.RowStyleProperty, app.Resources["TableRow"]));
                style.Setters.Add(new Setter(DataGrid.CellStyleProperty, app.Resources["CompactDataGridCell"]));
                style.Setters.Add(new Setter(DataGrid.RowBackgroundProperty, null));
            }
            app.Resources[type] = style;
        }
        var accent = WithMetrics(typeof(Button), app.TryFindResource("AccentButtonStyle") as Style,
            (Style)app.Resources["CompactButton"]);
        accent.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        app.Resources["AccentButton"] = accent;
        app.Resources[typeof(DataGridCell)] = app.Resources["CompactDataGridCell"];
        app.Resources[typeof(ListBoxItem)] = app.Resources["ListRowItem"];
    }

    private static Style WithMetrics(Type type, Style? native, Style metrics)
    {
        var style = native is null ? new Style(type) : new Style(type, native);
        foreach (Setter setter in metrics.Setters)
            style.Setters.Add(new Setter(setter.Property, setter.Value));
        return style;
    }
}

public sealed record ThemeChoice(AppTheme Mode, string DisplayName);
