using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TidyUpMyFiles.App.Views;

/// <summary>
/// A rounded square in a section colour with a white glyph (the Mac app's GradientIcon). Set <c>Background</c>
/// to the tile brush; a light-to-dark sheen on top gives every colour the same soft top-to-bottom shading.
/// </summary>
public sealed class IconTile : Border
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(IconTile), new PropertyMetadata("", (tile, e) => ((IconTile)tile).glyph.Text = (string)e.NewValue));

    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(
        nameof(Shape), typeof(Geometry), typeof(IconTile), new PropertyMetadata(null, (tile, _) => ((IconTile)tile).ShowShapeOrGlyph()));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(IconTile), new PropertyMetadata(28.0, (tile, _) => ((IconTile)tile).Resize()));

    private static readonly Brush Sheen = MakeSheen();

    private readonly Border sheen = new() { Background = Sheen };
    private readonly TextBlock glyph = new()
    {
        Foreground = Brushes.White,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
    };

    private readonly Path shape = new()
    {
        Fill = Brushes.White,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    public IconTile()
    {
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        Child = new Grid { Children = { sheen, glyph, shape } };
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Focusable = false;
        Resize();
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>A drawn symbol shown instead of <see cref="Glyph"/>, for symbols the icon fonts lack.</summary>
    public Geometry? Shape
    {
        get => (Geometry?)GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    /// <summary>Width and height in pixels; the corners and the glyph follow it.</summary>
    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    private void Resize()
    {
        var size = Size;
        Width = size;
        Height = size;
        CornerRadius = new CornerRadius(size * 0.28);
        sheen.CornerRadius = CornerRadius;
        glyph.FontSize = Math.Round(size * 0.5);
        shape.Width = shape.Height = Math.Round(size * 0.52);
    }

    private void ShowShapeOrGlyph()
    {
        shape.Data = Shape;
        shape.Visibility = Shape is null ? Visibility.Collapsed : Visibility.Visible;
        glyph.Visibility = Shape is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static LinearGradientBrush MakeSheen()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.5));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x1A, 0x00, 0x00, 0x00), 1));
        brush.Freeze();
        return brush;
    }
}
