using System.ComponentModel;
using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App.ViewModels;

public enum OverviewStage
{
    Setup, Scan, Working, Results, Done,
}

/// <summary>A "where it goes" chip after a scan: folder name (or Recycle Bin) and how many files.</summary>
public sealed record DestinationChip(string Title, string Glyph, string Count, string Help);

/// <summary>A recent step: file name, what happened, and its status in words and as an icon.</summary>
public sealed record ActivityLine(string FileName, string Detail, string Glyph, string StatusText, string BrushKey);

/// <summary>A ready-made rule in the Overview's list, with an Add button or an "already added" mark.</summary>
public sealed record TemplateRow(string Title, string Detail, string Glyph, string BrushKey, bool Installed, RelayCommand AddCommand)
{
    public string AddName => $"Add template {Title}";

    public string InstalledName => $"{Title} already added";
}

/// <summary>
/// The Overview: one button leads the way (Start → Scan → See results → All tidy), with today's numbers,
/// recent activity and the ready-made rules.
/// </summary>
public sealed class OverviewModel : ObservableObject, IDisposable
{
    private readonly AppModel model;

    public OverviewModel(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        OrbCommand = new RelayCommand(PressOrb, () => Stage != OverviewStage.Working);
        WatchFolderCommand = new RelayCommand(model.AddFolder);
        UndoLastCommand = new RelayCommand(model.UndoLast);
        OpenRulesCommand = new RelayCommand(() => model.Section = AppSection.Rules);
        OpenActivityCommand = new RelayCommand(() => model.Section = AppSection.Activity);
        OpenPreviewCommand = new RelayCommand(() => model.Section = AppSection.Preview);
        ScanAgainCommand = new RelayCommand(model.SimulateAll);
        ClearResultsCommand = new RelayCommand(() => model.Discard(model.Previews));
        SeeWhatHappenedCommand = new RelayCommand(() => model.ShowRun(model.LastRun?.BatchIds is [var first, ..] ? first : null));
        UndoRunCommand = new RelayCommand(() =>
        {
            if (model.LastRun is { } report)
            {
                model.UndoRun(report);
            }
        });
        UseRecommendedCommand = new RelayCommand(model.InstallRecommended);
        model.PropertyChanged += OnModelChanged;
    }

    public RelayCommand OrbCommand { get; }

    public RelayCommand WatchFolderCommand { get; }

    public RelayCommand UndoLastCommand { get; }

    public RelayCommand OpenRulesCommand { get; }

    public RelayCommand OpenActivityCommand { get; }

    public RelayCommand OpenPreviewCommand { get; }

    public RelayCommand ScanAgainCommand { get; }

    public RelayCommand ClearResultsCommand { get; }

    public RelayCommand SeeWhatHappenedCommand { get; }

    public RelayCommand UndoRunCommand { get; }

    public RelayCommand UseRecommendedCommand { get; }

    public OverviewStage Stage
    {
        get
        {
            if (model.FolderCount == 0)
            {
                return OverviewStage.Setup;
            }

            if (model.Busy)
            {
                return OverviewStage.Working;
            }

            if (model.Previews.Count > 0)
            {
                return OverviewStage.Results;
            }

            return model.LastRun is null ? OverviewStage.Scan : OverviewStage.Done;
        }
    }

    private bool Scanning => model.Progress?.Kind == WorkKind.Simulating;

    // Stat tiles

    public string TodayCount => Number(model.TodayCount);

    public string PreviewCount => Number(model.Previews.Count);

    public string FolderCount => Number(model.FolderCount);

    public string RuleCount => Number(model.RuleCount);

    // The main button

    public string OrbTitle => Stage switch
    {
        OverviewStage.Setup => "Start",
        OverviewStage.Scan => "Scan",
        OverviewStage.Working => Scanning ? "Scanning…" : "Tidying…",
        OverviewStage.Results => "See results",
        _ => "All tidy",
    };

    public string? OrbSubtitle => Stage switch
    {
        OverviewStage.Setup => "Set up rules",
        OverviewStage.Scan => $"{Number(model.FolderCount)} folder(s)",
        OverviewStage.Working => model.Progress is { } work
            ? $"{Number(Math.Min(work.Done + 1, work.Total))} of {Number(work.Total)}"
            : null,
        OverviewStage.Results => $"{Number(model.Previews.Count)} file(s) found",
        _ => "Scan again",
    };

    public string OrbGlyph => Stage switch
    {
        OverviewStage.Setup => "",
        OverviewStage.Scan => "",
        OverviewStage.Working => "",
        OverviewStage.Results => "",
        _ => "",
    };

    public string OrbHelp => Stage switch
    {
        OverviewStage.Setup => "Adds the recommended rules (they only preview until you turn them on)",
        OverviewStage.Scan => "Looks at your watched folders and shows what could be tidied. Nothing moves yet.",
        OverviewStage.Working => "Working — the banner at the top shows details and has Cancel",
        OverviewStage.Results => "Open Preview to check where each file would go. Nothing moves until you press Run there.",
        _ => "Everything found was tidied. Press to look again.",
    };

    public bool IsWorking => Stage == OverviewStage.Working;

    public string Headline => Stage switch
    {
        OverviewStage.Setup => "Let's set up your first folder.",
        OverviewStage.Scan => "Ready when you are.",
        OverviewStage.Working => Scanning ? "Scanning your folders…" : "Tidying…",
        OverviewStage.Results => $"Scan finished — {Number(model.Previews.Count)} file(s) found",
        _ => "All tidy ✓",
    };

    public string Explanation => Stage switch
    {
        OverviewStage.Setup => "Press Start to add the recommended rules. They only preview — nothing moves until you say so.",
        OverviewStage.Scan =>
            $"Press Scan to see what can be tidied in your {Number(model.FolderCount)} watched folder(s). Nothing moves until you press Tidy.",
        OverviewStage.Working => Scanning ? "Only looking — nothing is moved while scanning." : "Every step is logged and can be undone.",
        OverviewStage.Results => "Nothing has moved. See results to check each file's from → to, then run what you want in Preview.",
        _ => model.LastRun is { } report ? $"{report.Summary}. Every step can be undone." : "",
    };

    public bool ShowsResults => Stage == OverviewStage.Results;

    public bool ShowsDone => Stage == OverviewStage.Done;

    public bool ShowsUndoLast => Stage != OverviewStage.Done;

    public bool ShowsUndoRun => ShowsDone && model.LastRun is { Done.Count: > 0 };

    /// <summary>Where the scanned files will go: the four busiest places, then "N more place(s)".</summary>
    public IReadOnlyList<DestinationChip> Destinations
    {
        get
        {
            const string RecycleBin = "Recycle Bin";
            Dictionary<string, int> counts = [];
            List<string> order = [];
            foreach (var detail in model.PreviewDetails)
            {
                var key = detail.GoesToTrash ? RecycleBin
                    : detail.DestinationFolder is { } folder ? FolderPaths.Stored(folder) : "Stays";
                if (!counts.TryAdd(key, 1))
                {
                    counts[key]++;
                }
                else
                {
                    order.Add(key);
                }
            }

            var top = order.OrderByDescending(key => counts[key]).Take(4).ToList();
            List<DestinationChip> chips =
            [
                .. top.Select(key => new DestinationChip(
                    key == RecycleBin ? RecycleBin : FolderPaths.LastName(key),
                    key == RecycleBin ? "" : "",
                    Number(counts[key]),
                    $"{Number(counts[key])} file(s) go to {key}")),
            ];
            var rest = order.Count - top.Count;
            if (rest > 0)
            {
                var restCount = order.Where(key => !top.Contains(key)).Sum(key => counts[key]);
                chips.Add(new DestinationChip($"{Number(rest)} more place(s)", "", Number(restCount),
                    $"{Number(restCount)} file(s) go to other folders (see Review details)"));
            }

            return chips;
        }
    }

    // Recommended rules bar

    public bool ShowsMissingRecommended => model.MissingRecommendedCount > 0;

    public string MissingRecommendedText => $"{Number(model.MissingRecommendedCount)} recommended rule(s) not set up yet.";

    public bool ShowsPreviewingRecommended => !ShowsMissingRecommended && model.RecommendedInPreviewCount > 0;

    public string PreviewingRecommendedText => $"{Number(model.RecommendedInPreviewCount)} recommended rule(s) are only previewing.";

    public string GoLiveQuestion => $"Turn on {Number(model.RecommendedInPreviewCount)} recommended rule(s)?";

    public static string GoLiveExplanation =>
        "Matching files will be moved automatically from now on, and old installers go to the Recycle Bin. Every step is logged and can be undone.";

    // Cards

    public bool HasNoRecent => model.Recent.Count == 0;

    public IReadOnlyList<ActivityLine> Recent => [.. model.Recent.Take(5).Select(Line)];

    public IReadOnlyList<TemplateRow> TemplateRows =>
    [
        .. Templates.All.Select(template => new TemplateRow(
            template.Title, template.Detail, TemplateStyle.Glyph(template.Id), TemplateStyle.BrushKey(template.Id),
            model.IsInstalled(template), new RelayCommand(() => model.Install(template)))),
    ];

    public void MakeRecommendedLive() => model.MakeRecommendedLive();

    public void Dispose() => model.PropertyChanged -= OnModelChanged;

    internal static ActivityLine Line(ActivityRecord record) => new(
        Path.GetFileName(record.SourcePath),
        $"{record.Action} · {record.RuleName}",
        record.Status switch
        {
            ActivityStatus.Done => "",
            ActivityStatus.Skipped => "",
            ActivityStatus.Failed => "",
            _ => "",
        },
        record.Status.RawValue(),
        record.Status switch
        {
            ActivityStatus.Done => "DoneBrush",
            ActivityStatus.Failed => "DangerBrush",
            ActivityStatus.Undone => "InfoBrush",
            _ => "TextSecondaryBrush",
        });

    private static string Number(int value) => value.ToString(CultureInfo.CurrentCulture);

    private void PressOrb()
    {
        switch (Stage)
        {
            case OverviewStage.Setup when model.MissingRecommendedCount > 0:
                model.InstallRecommended();
                break;
            case OverviewStage.Setup:
                model.AddFolder();
                break;
            case OverviewStage.Scan:
                model.SimulateAll();
                break;
            case OverviewStage.Results:
                model.Section = AppSection.Preview;
                break;
            case OverviewStage.Done:
                model.LastRun = null;
                model.SimulateAll();
                break;
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.Section) or nameof(AppModel.Message) or nameof(AppModel.MessageActions):
                return;
            case nameof(AppModel.Progress) or nameof(AppModel.Busy) or nameof(AppModel.OperationTitle):
                // Progress changes many times a second during a run: only the main button and its words follow it.
                foreach (var name in StageProperties)
                {
                    OnChanged(name);
                }

                break;
            default:
                OnChanged(string.Empty);
                break;
        }

        OrbCommand.Refresh();
    }

    private static readonly string[] StageProperties =
    [
        nameof(Stage), nameof(OrbTitle), nameof(OrbSubtitle), nameof(OrbGlyph), nameof(OrbHelp), nameof(IsWorking), nameof(Headline),
        nameof(Explanation), nameof(ShowsResults), nameof(ShowsDone), nameof(ShowsUndoLast), nameof(ShowsUndoRun),
    ];
}
