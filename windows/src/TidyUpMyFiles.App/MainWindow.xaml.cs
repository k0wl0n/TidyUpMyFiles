using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TidyUpMyFiles.App.Platform;
using TidyUpMyFiles.App.ViewModels;
using TidyUpMyFiles.App.Views;

namespace TidyUpMyFiles.App;

/// <summary>The main window: a sidebar with the seven sections and the selected section's screen.</summary>
public partial class MainWindow : Window
{
    private readonly AppModel model;
    private readonly IReadOnlyList<SectionItem> sections;
    private OverviewView? overviewView;
    private RulesView? rulesView;
    private PreviewView? previewView;
    private ActivityView? activityView;
    private SmartTrashView? smartTrashView;
    private AIView? aiView;
    private GeneralView? generalView;
    private RunReportCard? reportCard;

    public MainWindow(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        InitializeComponent();
        DataContext = model;
        sections = [.. AppSections.All.Select(section => new SectionItem(section))];
        SectionList.ItemsSource = sections;
        model.PropertyChanged += OnModelChanged;
        Closed += (_, _) =>
        {
            model.PropertyChanged -= OnModelChanged;
            overviewView?.Model.Dispose();
            rulesView?.Model.Dispose();
            previewView?.Model.Dispose();
            activityView?.Model.Dispose();
            smartTrashView?.Model.Dispose();
            aiView?.Model.Dispose();
            generalView?.Model.Dispose();
            reportCard?.Model.Dispose();
        };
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
        HeaderTile.Glyph = section.Glyph();
        HeaderTile.Shape = section.ShapeKey() is { } shapeKey ? TryFindResource(shapeKey) as Geometry : null;
        HeaderTitle.Text = section.Title();
        HeaderSubtitle.Text = section.Subtitle();
        // The Overview tells the same story around its main button; every other screen shows the run report above it.
        ReportCard.Content = section == AppSection.Overview ? null : ReportScreen;
        SectionContent.Content = section switch
        {
            AppSection.Overview => OverviewScreen,
            AppSection.Rules => RulesScreen,
            AppSection.Preview => PreviewScreen,
            AppSection.Activity => ActivityScreen,
            AppSection.SmartTrash => SmartTrashScreen,
            AppSection.Ai => AIScreen,
            AppSection.General => GeneralScreen,
            _ => ComingNext(section),
        };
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

    /// <summary>The Overview and Rules screens are made once and kept, so the selection survives switching sections.</summary>
    private OverviewView OverviewScreen => overviewView ??= new OverviewView(new OverviewModel(model));

    private RulesView RulesScreen => rulesView ??= new RulesView(new RulesListModel(model));

    private PreviewView PreviewScreen => previewView ??= new PreviewView(new PreviewModel(model));

    private ActivityView ActivityScreen => activityView ??= new ActivityView(new ActivityModel(model));

    private SmartTrashView SmartTrashScreen => smartTrashView ??= new SmartTrashView(new SmartTrashModel(model));

    private AIView AIScreen => aiView ??= new AIView(new AIModel(model, new CredentialManagerKeys()));

    private GeneralView GeneralScreen => generalView ??= new GeneralView(new GeneralModel(model, new LaunchAtLogin()));

    private RunReportCard ReportScreen => reportCard ??= new RunReportCard(new RunReportModel(model));

    /// <summary>Screenshot scenes that open a rule or a folder in Rules, or stage Preview, Activity or the run report.</summary>
    internal void StageScene(string? scene)
    {
        switch (scene)
        {
            case "preview-folded" or "preview-attention":
                model.Section = AppSection.Preview;
                PreviewScreen.Model.StageScene(scene);
                break;
            case "activity-steps":
                model.Section = AppSection.Activity;
                ActivityScreen.Model.Mode = ActivityMode.Steps;
                break;
            case "ai-suggestions":
                model.Section = AppSection.Ai;
                break;
            case "smart-trash":
                model.Section = AppSection.SmartTrash;
                SmartTrashScreen.Model.StageScene();
                break;
            case "general":
                model.Section = AppSection.General;
                break;
            case "report" when model.Section == AppSection.Overview:
                model.Section = AppSection.Activity;
                break;
        }

        if (scene is "rule-editor" or "rule-live" or "rules-folder")
        {
            model.Section = AppSection.Rules;
            RulesScreen.Model.StageScene(scene, Environment.GetEnvironmentVariable("TIDYUP_SHOT_RULE"));
        }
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

    public Geometry? Shape => Section.ShapeKey() is { } key ? Application.Current?.TryFindResource(key) as Geometry : null;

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
