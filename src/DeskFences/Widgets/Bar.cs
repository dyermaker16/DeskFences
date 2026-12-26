using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskFences.Widgets;

// A thin rounded bar in the theme's accent colour, filled from the left.
public sealed class Bar : Grid
{
    private readonly ColumnDefinition _used = new();
    private readonly ColumnDefinition _free = new();

    public Bar()
    {
        Height = 6;
        ColumnDefinitions.Add(_used);
        ColumnDefinitions.Add(_free);
        var track = new Border
        {
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        };
        SetColumnSpan(track, 2);
        Children.Add(track);
        var fill = new Border { CornerRadius = new CornerRadius(3) };
        fill.SetResourceReference(Border.BackgroundProperty, "FenceAccent");
        Children.Add(fill);
        Show(0);
    }

    // share: 0 to 1.
    public void Show(double share)
    {
        share = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        _used.Width = new GridLength(share, GridUnitType.Star);
        _free.Width = new GridLength(1 - share, GridUnitType.Star);
    }
}
