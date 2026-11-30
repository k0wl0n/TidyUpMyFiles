using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TidyUpMyFiles.App.Views;

/// <summary><c>views:Hint.Text="pdf, docx"</c>: grey example text inside an empty text box (the Mac placeholder).</summary>
public static class Hint
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Hint), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(TextProperty);
    }

    public static void SetText(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox box)
        {
            return;
        }

        box.Loaded -= Update;
        box.TextChanged -= Update;
        box.Loaded += Update;
        box.TextChanged += Update;
        Update(box, null);
    }

    private static void Update(object sender, RoutedEventArgs? e)
    {
        if (sender is not TextBox box || AdornerLayer.GetAdornerLayer(box) is not { } layer)
        {
            return;
        }

        var existing = layer.GetAdorners(box)?.OfType<HintAdorner>().FirstOrDefault();
        var wanted = box.Text.Length == 0 && GetText(box) is { Length: > 0 };
        if (wanted && existing is null)
        {
            layer.Add(new HintAdorner(box));
        }
        else if (!wanted && existing is not null)
        {
            layer.Remove(existing);
        }
        else
        {
            existing?.InvalidateVisual();
        }
    }

    private sealed class HintAdorner : Adorner
    {
        public HintAdorner(TextBox box)
            : base(box)
        {
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var box = (TextBox)AdornedElement;
            var brush = Application.Current?.TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
            var text = new FormattedText(
                GetText(box) ?? "", System.Globalization.CultureInfo.CurrentUICulture, box.FlowDirection,
                new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch), box.FontSize, brush,
                VisualTreeHelper.GetDpi(box).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, box.ActualWidth - box.Padding.Left - box.Padding.Right - 8),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            var top = Math.Max(0, (box.ActualHeight - text.Height) / 2);
            drawingContext.DrawText(text, new Point(box.Padding.Left + box.BorderThickness.Left + 2, top));
        }
    }
}
