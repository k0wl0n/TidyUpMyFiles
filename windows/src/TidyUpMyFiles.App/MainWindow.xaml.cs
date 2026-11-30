using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace TidyUpMyFiles.App;

/// <summary>The main window: a sidebar with the seven sections and the selected section's screen.</summary>
public partial class MainWindow : Window
{
    private readonly AppModel model;
    private readonly IReadOnlyList<SectionItem> sections;

    public MainWindow(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        InitializeComponent();
        DataContext = model;
        sections = [.. AppSections.All.Select(section => new SectionItem(section))];
        SectionList.ItemsSource = sections;
        model.PropertyChanged += OnModelChanged;
        Closed += (_, _) => model.PropertyChanged -= OnModelChanged;
        ShowSection();
        UpdateBadges();
        UpdateProgress();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.Section):
                ShowSection();
                break;
            case nameof(AppModel.PreviewBadge) or nameof(AppModel.AiBadge):
                UpdateBadges();
                break;
            case nameof(AppModel.Progress) or nameof(AppModel.Busy):
                UpdateProgress();
                break;
        }
    }

    private void ShowSection()
    {
        var section = model.Section;
        // The Overview tells its own story around its main button, so it has no header.
        Header.Visibility = section == AppSection.Overview ? Visibility.Collapsed : Visibility.Visible;
        HeaderTile.SetResourceReference(Border.BackgroundProperty, section.TileBrushKey());
        HeaderGlyph.Text = section.Glyph();
        HeaderTitle.Text = section.Title();
        HeaderSubtitle.Text = section.Subtitle();
        SectionContent.Content = section == AppSection.Overview ? OverviewSummary() : ComingNext(section);
    }

    private void UpdateBadges()
    {
        foreach (var item in sections)
        {
            item.Badge = item.Section switch
            {
                AppSection.Preview => model.PreviewBadge,
                AppSection.Ai => model.AiBadge,
                _ => null,
            };
        }
    }

    private void UpdateProgress()
    {
        var progress = model.Progress;
        WorkProgressBar.IsIndeterminate = progress is not { Total: > 0 };
        WorkProgressBar.Value = progress?.Fraction ?? 0;
    }

    /// <summary>The Overview's basic numbers until its full screen arrives.</summary>
    private static StackPanel OverviewSummary()
    {
        var stats = new UniformGrid { Columns = 4 };
        stats.Children.Add(Stat(nameof(AppModel.TodayCount), "Tidied today", AppSection.Overview));
        stats.Children.Add(Stat("Previews.Count", "Waiting in preview", AppSection.Preview));
        stats.Children.Add(Stat(nameof(AppModel.FolderCount), "Folders watched", AppSection.Rules));
        stats.Children.Add(Stat(nameof(AppModel.RuleCount), "Rules", AppSection.Ai));
        var panel = new StackPanel();
        panel.Children.Add(stats);
        panel.Children.Add(ComingNext(AppSection.Overview));
        return panel;
    }

    private static Border Stat(string path, string label, AppSection tileSection)
    {
        var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
        tile.SetResourceReference(Border.BackgroundProperty, tileSection.TileBrushKey());
        tile.Child = new TextBlock
        {
            Text = tileSection.Glyph(),
            FontSize = 16,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ((TextBlock)tile.Child).SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");

        var value = new TextBlock { FontSize = 26, FontWeight = FontWeights.Bold };
        value.SetBinding(TextBlock.TextProperty, new Binding(path));
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var caption = new TextBlock { Text = label, FontSize = 12 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(value);
        text.Children.Add(caption);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(tile);
        row.Children.Add(text);
        var card = new Border { Child = row, Margin = new Thickness(0, 0, 12, 0) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    /// <summary>Placeholder for screens that are still being built.</summary>
    private static TextBlock ComingNext(AppSection section)
    {
        var text = new TextBlock
        {
            Text = $"{section.Title()}: coming next.",
            FontSize = 14,
            Margin = new Thickness(0, 18, 0, 0),
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return text;
    }
}

/// <summary>One row in the sidebar.</summary>
public sealed class SectionItem(AppSection section) : INotifyPropertyChanged
{
    private string? badge;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppSection Section { get; } = section;

    public string Title => Section.Title();

    public string Tooltip => Section.Tooltip();

    public string Glyph => Section.Glyph();

    public Brush? Tile => Application.Current?.TryFindResource(Section.TileBrushKey()) as Brush;

    public string? Badge
    {
        get => badge;
        set
        {
            if (badge != value)
            {
                badge = value;
                OnChanged();
            }
        }
    }

    private void OnChanged([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Collapses an element while the bound value is null or empty text.</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null or "" ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
