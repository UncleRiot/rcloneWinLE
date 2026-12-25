using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Threading;
using RcloneWinLE.Core;
using RcloneWinLE.Services;
using Forms = System.Windows.Forms;

namespace RcloneWinLE;

public partial class MainWindow
{
    // ANCHOR TRAY_MOUNT_STATE: blinking dot while mounting, check when idle, cross on failure,
    // blinking red arrow up while uploading, blinking green arrow down while downloading.
    // The white arrow of the application icon never appears in the tray.
    private enum TrayGlyph { None, Dot, Check, Cross, Upload, Download }

    private readonly Dictionary<TrayGlyph, Icon> _trayGlyphIcons = [];
    private readonly HashSet<Guid> _failedMounts = [];
    private DispatcherTimer? _trayBlink;
    private bool _blinkOn;

    private IEnumerable<MountState> MountStates() => _mounts is null ? [] :
        _settings.Mappings.Select(m => _mounts.GetStatus(m.Id).State);

    private bool IsMounting => MountStates().Any(s => s is MountState.Connecting or MountState.Reconnecting);

    private bool HasMountFailure => MountStates().Any(s => s == MountState.Error) ||
        _settings.Mappings.Any(m => _failedMounts.Contains(m.Id) && _mounts?.GetStatus(m.Id).State != MountState.Connected);

    private void UpdateTrayBlink(bool blink)
    {
        if (blink)
        {
            if (_trayBlink is null)
            {
                _trayBlink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _trayBlink.Tick += (_, _) => { _blinkOn = !_blinkOn; RefreshTransferTray(); };
            }
            if (!_trayBlink.IsEnabled) { _blinkOn = true; _trayBlink.Start(); }
        }
        else _trayBlink?.Stop();
    }

    private Icon GlyphIcon(TrayGlyph glyph)
    {
        if (!_trayGlyphIcons.TryGetValue(glyph, out var icon))
            _trayGlyphIcons[glyph] = icon = BuildGlyphIcon(_trayBaseIcon!, glyph);
        return icon;
    }

    // The artwork has a wide empty margin; in the tray the cloud uses the full icon width.
    private static Icon BuildTrayBaseIcon(Stream stream, int size)
    {
        using var large = new Icon(stream, 256, 256);
        using var source = large.ToBitmap();
        int left = source.Width, top = source.Height, right = 0, bottom = 0;
        for (int x = 0; x < source.Width; x++)
            for (int y = 0; y < source.Height; y++)
                if (source.GetPixel(x, y).A > 16)
                { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        float width = right - left + 1, height = bottom - top + 1, scale = size / Math.Max(width, height);
        using var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, new RectangleF((size - width * scale) / 2, (size - height * scale) / 2, width * scale, height * scale),
                new RectangleF(left, top, width, height), GraphicsUnit.Pixel);
        }
        return CloneIcon(bitmap);
    }

    // The arrow is painted over in the cloud's own colour, then the glyph takes its place.
    // ANCHOR TRAY_GLYPH_STYLE: all glyphs stay inside the cloud and share the same thin stroke.
    private static Icon BuildGlyphIcon(Icon original, TrayGlyph glyph)
    {
        int size = original.Width;
        using var bitmap = original.ToBitmap();
        Color cloud = bitmap.GetPixel(size / 4, size * 5 / 8);
        for (int x = 0; x < bitmap.Width; x++)
            for (int y = 0; y < bitmap.Height; y++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (pixel.A > 0) bitmap.SetPixel(x, y, Color.FromArgb(pixel.A, cloud));
            }
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            // Coordinates span 0..1 and are shrunk per glyph so that, halo included, nothing leaves the cloud outline.
            float scale = glyph switch { TrayGlyph.Check => 0.45f, TrayGlyph.Cross => 0.43f, _ => 0.51f };
            PointF At(float x, float y) => new((0.5f + (x - 0.5f) * scale) * size, (0.475f + (y - 0.5f) * scale) * size);
            Color green = Color.FromArgb(30, 160, 70), red = Color.FromArgb(211, 45, 45);
            void Stroke(Color color, params PointF[][] lines)
            {
                using var halo = new Pen(Color.White, size * 0.20f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                using var pen = new Pen(color, size * 0.11f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                foreach (var line in lines) graphics.DrawLines(halo, line);
                foreach (var line in lines) graphics.DrawLines(pen, line);
            }
            if (glyph == TrayGlyph.Check) Stroke(green, [At(0.10f, 0.53f), At(0.37f, 0.86f), At(0.86f, 0.22f)]);
            else if (glyph == TrayGlyph.Cross) Stroke(red, [At(0.14f, 0.14f), At(0.86f, 0.86f)], [At(0.86f, 0.14f), At(0.14f, 0.86f)]);
            else if (glyph == TrayGlyph.Upload) Stroke(red, [At(0.5f, 0.90f), At(0.5f, 0.10f)], [At(0.18f, 0.42f), At(0.5f, 0.10f), At(0.82f, 0.42f)]);
            else if (glyph == TrayGlyph.Download) Stroke(green, [At(0.5f, 0.10f), At(0.5f, 0.90f)], [At(0.18f, 0.58f), At(0.5f, 0.90f), At(0.82f, 0.58f)]);
            else if (glyph == TrayGlyph.Dot)
            {
                float d = size * 0.32f, cx = size * 0.5f, cy = size * 0.54f;
                using var rim = new SolidBrush(Color.White);
                using var fill = new SolidBrush(Color.FromArgb(40, 200, 80));
                graphics.FillEllipse(rim, cx - d / 2 - size * 0.04f, cy - d / 2 - size * 0.04f, d + size * 0.08f, d + size * 0.08f);
                graphics.FillEllipse(fill, cx - d / 2, cy - d / 2, d, d);
            }
        }
        return CloneIcon(bitmap);
    }

    // ANCHOR MOUNT_NOTIFICATION: one Windows notification for all drives about to be mounted.
    private void NotifyMounting(IEnumerable<DriveMapping> mappings)
    {
        if (!_settings.MountNotifications || _tray is null) return;
        string[] lines = mappings.Where(m => _mounts?.GetStatus(m.Id).State != MountState.Connected)
            .Select(m => L.Text("NotifyMounting", m.MountPoint, m.Name)).ToArray();
        if (lines.Length > 0) _tray.ShowBalloonTip(5000, L.Text("Rclonewinle"), string.Join(Environment.NewLine, lines), Forms.ToolTipIcon.None);
    }

    private void DisposeTrayState()
    {
        _trayBlink?.Stop();
        foreach (var icon in _trayGlyphIcons.Values) icon.Dispose();
        _trayGlyphIcons.Clear();
    }
}
