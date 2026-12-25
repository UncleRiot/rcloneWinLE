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
    private readonly TransferStatusView _content;
    private bool _ready, _closing;
    private readonly ToggleButton _pin = new();
    private readonly Button _closeButton = new();
    private int _visibilityGeneration;

    public TrayTransferWindow(System.Drawing.Point anchor, Func<TrayTransfer, bool, Task> changeExpiry, Func<TrayDriveControl, string, Task> changeLimit, Func<TrayDriveControl, bool, Task> recoverMount)
    {
        _anchor = anchor;
        _content = new TransferStatusView(changeExpiry, changeLimit, recoverMount, 5);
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
        _content.Reset();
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

    public void UpdateStatus(IReadOnlyList<TrayTransfer> items, bool available, bool debug, string summary, string total,
        Func<TrayTransfer, string> direction, string[] details, TrayDriveControl[] controls)
    {
        Title = AppIdentity.WindowTitle + " – " + L.Text("TrayTransferStatus");
        _closeButton.ToolTip = L.Text("TrayCloseWindow");
        AutomationProperties.SetName(_closeButton, L.Text("TrayCloseWindow"));
        string pinLabel = L.Text(Topmost ? "TrayUnpinWindow" : "TrayPinWindow");
        _pin.ToolTip = pinLabel;
        AutomationProperties.SetName(_pin, pinLabel);
        _content.Update(items, available, debug, summary, total, direction, details, controls);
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
