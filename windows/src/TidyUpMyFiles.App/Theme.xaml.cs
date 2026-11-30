using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TidyUpMyFiles.App;

/// <summary>
/// The app's colours. Windows controls follow light or dark mode through WPF Fluent (<c>ThemeMode</c>);
/// the app's own colours are swapped here to match, as <c>DynamicResource</c> brushes.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010", Justification = "A XAML resource dictionary; WPF defines its collection interfaces.")]
public partial class Theme : ResourceDictionary
{
    private static readonly string[] AdaptiveColors =
    [
        "Background", "Sidebar", "SidebarSelected", "CardFill", "CardStroke", "RowFill", "RowFillActive",
        "TextPrimary", "TextSecondary", "Info", "Done", "Warning", "Danger",
    ];

    public Theme()
    {
        InitializeComponent();
    }

    /// <summary>True when Windows apps are set to dark mode.</summary>
    public static bool SystemUsesDarkMode()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    /// <summary>Publishes the light or dark value of every colour, plus brushes made from the system accent colour.</summary>
    public void Apply(ResourceDictionary target, bool dark)
    {
        ArgumentNullException.ThrowIfNull(target);
        var mode = dark ? "Dark" : "Light";
        foreach (var name in AdaptiveColors)
        {
            target[name + "Brush"] = Frozen((Color)this[name + mode]);
        }

        target["SectionOverviewBrush"] = Frozen(SystemColors.AccentColor);
        target["AccentTextBrush"] = Frozen(dark ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark1);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
