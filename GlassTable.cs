using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RcloneWinLE;

// ANCHOR GLASS_TABLE: translucent sheet behind a table so the theme shines through, without a
// live blur. The corner radius is 8 physical pixels at every display scaling.
public sealed class GlassTable : Grid
{
    private const double RadiusPixels = 8;
    private readonly Border _sheet = new() { Opacity = 0.55 };

    public GlassTable()
    {
        _sheet.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
        Children.Add(_sheet);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Round();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Round();
    }

    private void Round()
    {
        double radius = RadiusPixels / VisualTreeHelper.GetDpi(this).DpiScaleX;
        _sheet.CornerRadius = new CornerRadius(radius);
        Clip = new RectangleGeometry(new Rect(RenderSize), radius, radius);
    }
}
