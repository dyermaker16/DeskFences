using System.Windows;
using System.Windows.Media;

namespace DeskFences;

// Draws a tile's icon. With a Plate brush (Liquid theme) every icon gets the same rounded shape,
// like on a phone: square pictures are cut to it, loose shapes are set on a small glass plate.
public sealed class IconView : FrameworkElement
{
    private const double PlateCorner = 0.24;   // of the size
    private const double InnerShare = 0.70;    // how much of the plate a loose shape fills

    public static readonly DependencyProperty TileProperty = DependencyProperty.Register(
        nameof(Tile), typeof(ItemTile), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlateProperty = DependencyProperty.Register(
        nameof(Plate), typeof(Brush), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RimProperty = DependencyProperty.Register(
        nameof(Rim), typeof(Brush), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IconView()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public ItemTile? Tile
    {
        get => (ItemTile?)GetValue(TileProperty);
        set => SetValue(TileProperty, value);
    }

    public Brush? Plate
    {
        get => (Brush?)GetValue(PlateProperty);
        set => SetValue(PlateProperty, value);
    }

    public Brush? Rim
    {
        get => (Brush?)GetValue(RimProperty);
        set => SetValue(RimProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        if (area.IsEmpty || Tile?.Icon is not { } icon)
            return;

        // Transparent brushes stand for "no plates": resources can't hold null.
        if (Plate is null or SolidColorBrush { Color.A: 0 })
        {
            dc.DrawImage(icon.Image, Inside(area, 48 / Math.Max(area.Width, 48)));
            return;
        }

        var corner = area.Width * PlateCorner;
        if (icon.FillsSquare)
        {
            dc.PushClip(new RectangleGeometry(area, corner, corner));
            dc.DrawImage(icon.Cropped, area);
            dc.Pop();
        }
        else
        {
            dc.DrawRoundedRectangle(Plate, null, area, corner, corner);
            dc.DrawImage(icon.Cropped, Fitted(Inside(area, InnerShare), icon.Cropped));
        }
        dc.DrawRoundedRectangle(null, new Pen(Rim, 1), Rect.Inflate(area, -0.5, -0.5), corner, corner);
    }

    private static Rect Inside(Rect area, double share)
    {
        double w = area.Width * share, h = area.Height * share;
        return new Rect(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    private static Rect Fitted(Rect area, ImageSource image)
    {
        var scale = Math.Min(area.Width / image.Width, area.Height / image.Height);
        double w = image.Width * scale, h = image.Height * scale;
        return new Rect(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }
}
