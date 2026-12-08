using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Shell;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RcloneWinLE.Core;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

// ANCHOR TRAY_STATUS_FLYOUT: native, themed non-modal activity window; consumes the existing tray view only.
internal sealed record TrayDriveControl(Guid Id, DateTimeOffset Start, string Drive, bool RcAvailable);

internal sealed class TrayTransferWindow : Window
{
    private System.Drawing.Point _anchor;
    private readonly StackPanel _content = new();
    private TrayTransfer[]? _lastItems;
    private string? _lastSummary, _lastTitle;
    private bool _lastAvailable, _lastDebug;
    private string[]? _lastDirections;
    private bool _ready, _closing;
    private readonly ToggleButton _pin = new();
    private readonly Button _closeButton = new();
    private int _visibilityGeneration;
    private readonly Func<TrayTransfer, bool, Task> _changeExpiry;
    private readonly Func<TrayDriveControl, string, Task> _changeLimit;
    private readonly Func<TrayDriveControl, bool, Task> _recoverMount;
    private string[]? _lastDetails;
    private TrayDriveControl[]? _lastControls;
    private readonly TextBlock _actionStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private bool _working;
    private int _visibleLimit = 5;

    public TrayTransferWindow(System.Drawing.Point anchor, Func<TrayTransfer, bool, Task> changeExpiry, Func<TrayDriveControl, string, Task> changeLimit, Func<TrayDriveControl, bool, Task> recoverMount)
    {
        _anchor = anchor;
        _changeExpiry = changeExpiry;
        _changeLimit = changeLimit;
        _recoverMount = recoverMount;
        Width = 340;
        MaxHeight = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = false;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        { CaptionHeight = 32, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        WindowStartupLocation = WindowStartupLocation.Manual;
        Opacity = 0;
        Content = BuildWindowContent();
        Loaded += (_, _) => { PositionNearTray(); Opacity = 1; _ready = true; };
        SizeChanged += (_, _) => { if (_ready && !_closing && IsVisible) PositionNearTray(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); } };
    }

    // ANCHOR TRAY_STATUS_CAPTION: focus loss never dismisses this window.
    // Topmost is the sole source of truth for the optional pin, retained while the flyout is reused.
    private FrameworkElement BuildWindowContent()
    {
        var root = new DockPanel();
        var caption = new DockPanel { Height = 32, LastChildFill = true };
        caption.SetResourceReference(Panel.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
        DockPanel.SetDock(caption, Dock.Top);
        root.Children.Add(caption);

        _closeButton.Content = new TextBlock { Text = "\u00D7", FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        ConfigureCaptionButton(_closeButton);
        _closeButton.Click += (_, _) => Dismiss();
        DockPanel.SetDock(_closeButton, Dock.Right);
        caption.Children.Add(_closeButton);

        // Familiar pushpin outline; the checked state rotates it upright.
        var pinGlyph = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 12,17 L 12,22 M 9,3 L 15,3 L 15,9 L 19,13 L 19,17 L 5,17 L 5,13 L 9,9 Z"),
            Stretch = Stretch.Uniform, Width = 15, Height = 15, StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        pinGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = _pin });
        _pin.Content = pinGlyph;
        ConfigureCaptionButton(_pin);
        _pin.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(Topmost)) { Source = this, Mode = BindingMode.TwoWay });
        void UpdatePin()
        {
            bool pinned = _pin.IsChecked == true;
            pinGlyph.RenderTransform = new RotateTransform(pinned ? 0 : 45);
            string label = L.Text(pinned ? "TrayUnpinWindow" : "TrayPinWindow");
            _pin.ToolTip = label;
            AutomationProperties.SetName(_pin, label);
        }
        _pin.Checked += (_, _) => UpdatePin();
        _pin.Unchecked += (_, _) => UpdatePin();
        UpdatePin();
        DockPanel.SetDock(_pin, Dock.Right);
        caption.Children.Add(_pin);

        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Resources/App.ico", UriKind.Absolute)) };
        DockPanel.SetDock(icon, Dock.Left);
        caption.Children.Add(icon);
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Title)) { Source = this });
        caption.Children.Add(title);
        root.Children.Add(new ScrollViewer { Content = _content, Padding = new Thickness(14), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return root;
    }

    private static void ConfigureCaptionButton(ButtonBase button)
    {
        button.Width = 36;
        button.Height = 30;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
    }

    // ANCHOR TRAY_STATUS_LIFETIME: user dismissal hides the reusable flyout.
    // Only application shutdown may destroy its HWND; mount lifetime is independent.
    internal void PrepareToShow(System.Drawing.Point anchor)
    {
        _anchor = anchor;
        _visibilityGeneration++;
        if (!_working)
        {
            _visibleLimit = 5;
            _actionStatus.Text = string.Empty;
            _lastItems = null;
        }
    }

    internal void ShowNearTray()
    {
        Show();
        PositionNearTray();
        Activate();
    }

    internal void Dismiss()
    {
        if (_closing || !IsVisible) return;
        _visibilityGeneration++;
        Hide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing) return;
        e.Cancel = true;
        // Hide only after WPF has returned from its native Closing callback.
        int generation = _visibilityGeneration;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_closing && generation == _visibilityGeneration && IsVisible) Dismiss();
        }, DispatcherPriority.Background);
    }

    internal void ClosePermanently()
    {
        if (_closing) return;
        _closing = true;
        _visibilityGeneration++;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _ready = false;
        base.OnClosed(e);
    }

    public void UpdateStatus(IReadOnlyList<TrayTransfer> items, bool available, bool debug, string summary,
        Func<TrayTransfer, string> direction, string[] details, TrayDriveControl[] controls)
    {
        string title = AppIdentity.WindowTitle + " – " + L.Text("TrayTransferStatus");
        var directions = items.Take(_visibleLimit).Select(direction).ToArray();
        if (_working || (_lastItems is not null && _lastItems.SequenceEqual(items) && _lastAvailable == available && _lastDebug == debug &&
            _lastSummary == summary && _lastTitle == title && _lastDirections!.SequenceEqual(directions) &&
            _lastDetails!.SequenceEqual(details) && _lastControls!.SequenceEqual(controls))) return;
        _lastItems = items.ToArray(); _lastAvailable = available; _lastDebug = debug;
        _lastSummary = summary; _lastTitle = title; _lastDirections = directions;
        _lastDetails = details; _lastControls = controls;
        Title = title;
        _closeButton.ToolTip = L.Text("TrayCloseWindow");
        AutomationProperties.SetName(_closeButton, L.Text("TrayCloseWindow"));
        string pinLabel = L.Text(Topmost ? "TrayUnpinWindow" : "TrayPinWindow");
        _pin.ToolTip = pinLabel;
        AutomationProperties.SetName(_pin, pinLabel);
        _content.Children.Clear();
        _content.Children.Add(new TextBlock { Text = (debug ? L.Text("TrayDebug") + " · " : "") + summary, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        for (int i = 0; i < Math.Min(items.Count, _visibleLimit); i++)
        {
            var item = items[i];
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            string arrow = item.Direction switch { TransferDirection.Upload => "↑  ", TransferDirection.Download => "↓  ", _ => "↔  " };
            row.Children.Add(new TextBlock { Text = arrow + item.File, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = string.IsNullOrEmpty(item.FullPath) ? item.File : item.FullPath, FontWeight = FontWeights.SemiBold });
            row.Children.Add(new TextBlock { Text = (item.Drive.Length == 0 ? "" : item.Drive + " · ") + directions[i] + (item.Percent is int percent ? $" · {percent}%" : ""), Margin = new Thickness(0, 2, 0, 4), TextWrapping = TextWrapping.Wrap });
            if (item.Percent is int p && item.Phase == TransferPhase.Active)
            {
                var progress = new ProgressBar { Height = 5, Minimum = 0, Maximum = 100, Value = p };
                if (!SystemParameters.HighContrast) progress.Foreground = new SolidColorBrush(Color.FromRgb(32, 165, 83));
                row.Children.Add(progress);
            }
            if (!debug && item.Phase == TransferPhase.Waiting && item.QueueId is not null)
            {
                if (item.EligibilitySeconds is int seconds) row.Children.Add(new TextBlock { Text = L.Text("TrayEligibleIn", seconds), TextWrapping = TextWrapping.Wrap });
                var actions = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
                actions.Children.Add(ActionButton(L.Text("TrayDefer"), () => _changeExpiry(item, true)));
                actions.Children.Add(ActionButton(L.Text("TrayResume"), () => _changeExpiry(item, false)));
                row.Children.Add(actions);
            }
            _content.Children.Add(row);
        }
        if (items.Count > _visibleLimit)
        {
            var more = new Button { Content = L.Text("TrayMoreFiles", items.Count - _visibleLimit), HorizontalAlignment = HorizontalAlignment.Left };
            more.Click += (_, _) => { _visibleLimit += 10; _lastItems = null; UpdateStatus(items, available, debug, summary, direction, details, controls); };
            _content.Children.Add(more);
        }
        foreach (string detail in details) _content.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        if (!available && items.Count > 0) _content.Children.Add(new TextBlock { Text = L.Text("TrayUnavailable"), TextWrapping = TextWrapping.Wrap });
        if (!debug && controls.Length > 0)
        {
            _content.Children.Add(new TextBlock { Text = L.Text("TrayNoActiveVfsCancel"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) });
            foreach (var drive in controls)
            {
                var panel = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
                panel.Children.Add(new TextBlock { Text = drive.Drive, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                if (drive.RcAvailable)
                {
                    panel.Children.Add(ActionButton(L.Text("TrayLimitDrive"), () => _changeLimit(drive, "1M")));
                    panel.Children.Add(ActionButton(L.Text("TrayLimitOff"), () => _changeLimit(drive, "off")));
                }
                panel.Children.Add(ActionButton(L.Text("TrayStopMount"), () => _recoverMount(drive, false)));
                panel.Children.Add(ActionButton(L.Text("TrayRetryMount"), () => _recoverMount(drive, true)));
                _content.Children.Add(panel);
            }
        }
        _content.Children.Add(_actionStatus);
    }

    private Button ActionButton(string caption, Func<Task> action)
    {
        var button = new Button { Content = caption, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 0, 4, 2) };
        button.Click += async (_, _) =>
        {
            if (_working) return;
            _working = true; button.IsEnabled = false;
            try { await action(); _actionStatus.Text = L.Text("TrayOperationDone"); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or TimeoutException or System.ComponentModel.Win32Exception or ArgumentException)
            { _actionStatus.Text = L.Text("TrayOperationFailed", ex.Message); }
            finally { _working = false; button.IsEnabled = true; _lastItems = null; }
        };
        return button;
    }

    private void PositionNearTray()
    {
        // WinForms screen bounds and native HWND coordinates are both physical pixels (including negative monitor origins).
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return;
        var screen = Forms.Screen.FromPoint(_anchor);
        var work = screen.WorkingArea;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        int x = Math.Clamp(_anchor.X - width / 2, work.Left, Math.Max(work.Left, work.Right - width));
        int y = Math.Clamp(_anchor.Y - height - 8, work.Top, Math.Max(work.Top, work.Bottom - height));
        // A top/side taskbar is handled by clamping against its monitor's working area.
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0015); // NOSIZE | NOZORDER | NOACTIVATE
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
