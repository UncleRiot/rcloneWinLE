// SEMANTIC ANCHOR [WPF OPTIONAL BACKDROP]: One element per window draws one cached frame
// behind existing content. It owns and disposes its timer/session; it neither changes
// host styles nor intercepts input or controls application settings persistence.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PortableThemes.Core;

namespace PortableThemes.Wpf;

public sealed class ThemeBackdropElement : FrameworkElement, IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly ThemeSession _session;
    private WriteableBitmap? _image;
    private Window? _window;
    private bool _active = true;
    private bool _disposed;

    public ThemeBackdropElement(ThemeDefinition definition, ThemeOptions? options = null)
    {
        _session = new ThemeSession(definition, options);
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TickInterval() };
        _timer.Tick += OnTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibilityChanged;
        IsHitTestVisible = false;
    }

    public ThemeSession Session => _session;
    public ThemeDiagnostics Diagnostics => _session.Diagnostics;

    public void Apply(ThemeDefinition definition)
    {
        _session.Apply(definition);
        _image = null;
        UpdateRunning();
        InvalidateVisual();
    }

    public void Configure(ThemeOptions options)
    {
        _session.SetOptions(options);
        _timer.Interval = TickInterval();
        UpdateRunning();
        InvalidateVisual();
    }

    private TimeSpan TickInterval() => TimeSpan.FromMilliseconds(
        Math.Clamp((int)Math.Round(1000.0 / _session.Options.TargetFps), 16, 200));

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.Activated += OnWindowActivated;
            _window.Deactivated += OnWindowDeactivated;
            _window.StateChanged += OnWindowStateChanged;
            _active = _window.IsActive;
        }
        UpdateRunning();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        _session.Pause();
        DetachWindow();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateRunning();
    private void OnWindowActivated(object? sender, EventArgs e) { _active = true; UpdateRunning(); }
    private void OnWindowDeactivated(object? sender, EventArgs e) { _active = false; UpdateRunning(); }
    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateRunning();
    private void OnTick(object? sender, EventArgs e) => InvalidateVisual();

    private void UpdateRunning()
    {
        if (_disposed) return;
        bool visible = IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized;
        bool animate = visible && (!_session.Options.PauseWhenInactive || _active) &&
                       _session.Definition.HasAnimation && !_session.Options.ReducedMotion;
        if (animate) { _session.Resume(); _timer.Start(); }
        else { _timer.Stop(); _session.Pause(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_disposed || _session.Definition.IsDefault || ActualWidth < 2 || ActualHeight < 2)
            return;
        var frame = _session.Render(Math.Max(2, (int)Math.Ceiling(ActualWidth)),
                                    Math.Max(2, (int)Math.Ceiling(ActualHeight)));
        if (_image is null || _image.PixelWidth != frame.Width || _image.PixelHeight != frame.Height)
            _image = new WriteableBitmap(frame.Width, frame.Height, 96, 96,
                PixelFormats.Bgra32, null);
        if (!MemoryMarshal.TryGetArray(frame.Pixels, out ArraySegment<byte> data) || data.Array is null)
            throw new InvalidOperationException("Theme frame buffer unavailable.");
        _image.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height),
            data.Array, frame.Stride, data.Offset);
        dc.DrawImage(_image, new Rect(0, 0, ActualWidth, ActualHeight));
    }

    private void DetachWindow()
    {
        if (_window is null) return;
        _window.Activated -= OnWindowActivated;
        _window.Deactivated -= OnWindowDeactivated;
        _window.StateChanged -= OnWindowStateChanged;
        _window = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        IsVisibleChanged -= OnVisibilityChanged;
        DetachWindow();
        _session.Dispose();
        _image = null;
    }
}
