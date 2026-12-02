using System.ComponentModel;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>The card shown after a run that changed something: what happened, with links to the details and Undo.</summary>
public sealed class RunReportModel : ObservableObject, IDisposable
{
    private readonly AppModel model;

    public RunReportModel(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        SeeWhatHappenedCommand = new RelayCommand(() => model.ShowRun(model.LastRun?.BatchIds is [var first, ..] ? first : null));
        UndoCommand = new RelayCommand(() =>
        {
            if (model.LastRun is { } report)
            {
                model.UndoRun(report);
            }
        });
        DismissCommand = new RelayCommand(() => model.LastRun = null);
        model.PropertyChanged += OnModelChanged;
    }

    private RunReport? Report => model.LastRun;

    public bool IsVisible => Report is not null;

    public string Title => Report is { } report ? (report.Cancelled ? "Stopped — " : "Finished — ") + report.Title : "";

    public string Summary => Report?.Summary ?? "";

    public string Examples => Report is { Examples.Count: > 0 } report ? string.Join("   ", report.Examples) + (report.Done.Count > 3 ? "   …" : "") : "";

    public bool HasProblems => Report is { Failed: > 0 };

    public string Glyph => HasProblems ? "" : "";

    public string BrushKey => HasProblems ? "SectionPreviewBrush" : "SectionActivityBrush";

    public bool ShowsUndo => Report is { Done.Count: > 0 };

    public RelayCommand SeeWhatHappenedCommand { get; }

    public RelayCommand UndoCommand { get; }

    public RelayCommand DismissCommand { get; }

    public void Dispose() => model.PropertyChanged -= OnModelChanged;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.LastRun))
        {
            OnChanged(string.Empty);
        }
    }
}
