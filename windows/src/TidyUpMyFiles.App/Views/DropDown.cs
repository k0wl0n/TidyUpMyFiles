using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

/// <summary><c>views:DropDown.Menu="{Binding SomeMenu}"</c> on a button opens that menu below it when pressed (mouse or keyboard).</summary>
public static class DropDown
{
    public static readonly DependencyProperty MenuProperty = DependencyProperty.RegisterAttached(
        "Menu", typeof(MenuSource), typeof(DropDown), new PropertyMetadata(null, OnMenuChanged));

    public static MenuSource? GetMenu(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (MenuSource?)element.GetValue(MenuProperty);
    }

    public static void SetMenu(DependencyObject element, MenuSource? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(MenuProperty, value);
    }

    private static void OnMenuChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is ButtonBase button)
        {
            button.Click -= Open;
            if (e.NewValue is not null)
            {
                button.Click += Open;
            }
        }
    }

    private static void Open(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button || GetMenu(button) is not { } source)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var entry in source.Build())
        {
            menu.Items.Add(Item(entry));
        }

        menu.IsOpen = true;
    }

    private static Control Item(MenuEntry entry)
    {
        if (entry.IsSeparator)
        {
            return new Separator();
        }

        // A TextBlock header keeps underscores in folder names from turning into access keys.
        var item = new MenuItem
        {
            Header = new TextBlock { Text = entry.Title, FontWeight = entry.IsHeader ? FontWeights.SemiBold : FontWeights.Normal },
            IsEnabled = entry.Enabled,
            IsChecked = entry.Checked,
        };
        System.Windows.Automation.AutomationProperties.SetName(item, entry.Title);
        if (entry.Children is { } children)
        {
            foreach (var child in children)
            {
                item.Items.Add(Item(child));
            }
        }
        else if (entry.Run is { } run)
        {
            item.Click += (_, _) => run();
        }

        return item;
    }
}

/// <summary>Turns a resource key (a brush name from Theme.xaml) into the brush.</summary>
public sealed class ResourceBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key ? Application.Current?.TryFindResource(key) as Brush : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Visible when false, collapsed when true.</summary>
public sealed class VisibleWhenFalseConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
