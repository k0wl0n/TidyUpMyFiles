using System.ComponentModel;
using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.App.ViewModels;

public enum ActivityMode
{
    Runs, Steps,
}

/// <summary>A small coloured label on a run ("12 moved", "1 failed").</summary>
public sealed record ActivityChip(string Text, string BrushKey);

/// <summary>The words and icons of the Activity screen.</summary>
public static class ActivityText
{
    public static string Title(string trigger) => trigger switch
    {
        "watch" => "New files tidied automatically",
        "scheduled" => "Scheduled check",
        "run now" => "Tidy now",
        "approved" => "Approved from Preview",
        "ai" => "AI suggestions approved",
        "cli" => "Command line run",
        "smart trash" => "Smart Trash",
        _ => trigger.Length == 0 ? trigger : char.ToUpperInvariant(trigger[0]) + trigger[1..],
    };

    public static string Glyph(string trigger) => trigger switch
    {
        "watch" => "",
        "scheduled" => "",
        "approved" => "",
        "ai" => "",
        "cli" => "",
        "smart trash" => "",
        _ => "",
    };

    public static string BrushKey(string trigger) => trigger switch
    {
        "watch" or "scheduled" => "SectionRulesBrush",
        "approved" => "SectionActivityBrush",
        "ai" => "SectionAiBrush",
        "smart trash" => "SectionSmartTrashBrush",
        _ => "SectionGeneralBrush",
    };

    public static string StatusGlyph(ActivityStatus status) => status switch
    {
        ActivityStatus.Done => "",
        ActivityStatus.Skipped => "",
        ActivityStatus.Failed => "",
        _ => "",
    };

    public static string StatusBrushKey(ActivityStatus status) => status switch
    {
        ActivityStatus.Done => "DoneBrush",
        ActivityStatus.Failed => "DangerBrush",
        ActivityStatus.Undone => "InfoBrush",
        _ => "TextSecondaryBrush",
    };

    public static IReadOnlyList<ActivityChip> Chips(RunSummary run)
    {
        List<ActivityChip> chips =
        [
            .. run.ActionCounts.OrderByDescending(pair => pair.Value).Take(3)
                .Select(pair => new ActivityChip($"{pair.Value} {RunReport.PastTense(pair.Key)}", "InfoBrush")),
        ];
        AddCount(chips, run.Count(ActivityStatus.Undone), "undone", "TextSecondaryBrush");
        AddCount(chips, run.Count(ActivityStatus.Skipped), "skipped", "WarningBrush");
        AddCount(chips, run.Count(ActivityStatus.Failed), "failed", "DangerBrush");
        return chips;
    }

    /// <summary>"MOVED" only when it really happened; otherwise "MOVE — SKIPPED", "MOVE — FAILED", "MOVE — UNDONE".</summary>
    public static string Tag(ActivityRecord record) => record.Status == ActivityStatus.Done
        ? RunReport.PastTense(record.Action).ToUpperInvariant()
        : $"{record.Action.ToUpperInvariant()} — {record.Status.RawValue().ToUpperInvariant()}";

    private static void AddCount(List<ActivityChip> chips, int count, string word, string brushKey)
    {
        if (count > 0)
        {
            chips.Add(new ActivityChip($"{count} {word}", brushKey));
        }
    }
}

/// <summary>One step as a card line and as a table row: status, file, action, and from → to (or why it didn't happen).</summary>
public sealed class StepRowModel(ActivityRecord record)
{
    public ActivityRecord Record { get; } = record;

    public string FileName => Path.GetFileName(Record.SourcePath);

    public string Time => Record.Timestamp.ToLocalTime().ToString("d MMM yyyy HH:mm:ss", CultureInfo.CurrentCulture);

    public string ClockTime => Record.Timestamp.ToLocalTime().ToString("T", CultureInfo.CurrentCulture);

    public string StatusText => Record.Status.RawValue();

    public string StatusGlyph => ActivityText.StatusGlyph(Record.Status);

    public string StatusBrushKey => ActivityText.StatusBrushKey(Record.Status);

    public string Rule => Record.RuleName;

    public string Action => Record.Action;

    public string From => PreviewText.Abbreviated(Record.SourcePath);

    public string ToOrNote => Record.TargetPath is { } target ? PreviewText.Abbreviated(target) : Record.Message;

    public string Tag => ActivityText.Tag(Record);

    public string FromLine => "from  " + PreviewText.Abbreviated(Path.GetDirectoryName(Record.SourcePath) ?? "") + "\\";

    public string? ToLine => Record.TargetPath is { } target ? "to    " + PreviewText.Abbreviated(target) : null;

    public string Message => Record.Message;

    public bool ShowsMessage => Record.Message.Length > 0 && Record.Status != ActivityStatus.Done;

    public string MessageBrushKey => Record.Status == ActivityStatus.Failed ? "DangerBrush" : "WarningBrush";

    public bool CanUndo => Record.CanUndo;

    public string AccessibleName => $"{FileName}, {Tag}, {Rule}";

    public override string ToString() => AccessibleName;
}

/// <summary>One run in "By run": a card that opens to show what happened to each file.</summary>
public sealed class RunCardModel : ObservableObject
{
    private readonly ActivityModel owner;
    private readonly RunSummary run;

    internal RunCardModel(ActivityModel owner, RunSummary run)
    {
        this.owner = owner;
        this.run = run;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        UndoCommand = new RelayCommand(Undo, () => CanUndo);
    }

    public long Id => run.Id;

    public string Title => ActivityText.Title(run.Trigger);

    public string Subtitle =>
        $"{PreviewText.Abbreviated(run.Folder)} · {run.StartedAt.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture)} · run {run.Id}";

    public string Glyph => ActivityText.Glyph(run.Trigger);

    public string BrushKey => ActivityText.BrushKey(run.Trigger);

    public IReadOnlyList<ActivityChip> Chips => ActivityText.Chips(run);

    public bool CanUndo => run.CanUndo;

    public bool IsFocused => owner.FocusedRunId == Id;

    public string ChevronGlyph => IsExpanded ? "" : "";

    public string FooterText => $"Also in the log file for {run.StartedAt.ToLocalTime().ToString("MMMM yyyy", CultureInfo.CurrentCulture)}.";

    public string AccessibleName => $"{Title}, {string.Join(", ", Chips.Select(chip => chip.Text))}";

    public bool IsExpanded
    {
        get => owner.IsExpanded(Id);
        set
        {
            owner.SetExpanded(Id, value);
            OnChanged(string.Empty);
        }
    }

    public IReadOnlyList<StepRowModel> Steps => owner.StepsOf(Id);

    public RelayCommand ToggleCommand { get; }

    public RelayCommand UndoCommand { get; }

    /// <summary>Undoes every step of this run, in the background.</summary>
    public void Undo() => owner.UndoRun(Id);

    public override string ToString() => AccessibleName;
}

/// <summary>
/// The history of everything the app did: grouped by run, or as a flat searchable list of steps, with undo
/// for a step or a whole run and a spreadsheet export.
/// </summary>
public sealed class ActivityModel : ObservableObject, IDisposable
{
    private static readonly string[] Actions =
        ["move", "copy", "rename", "archive", "add_tags", "remove_tags", "set_color", "trash", "open", "shell", "empty_trash"];

    private readonly AppModel model;
    private readonly HashSet<long> expanded = [];
    private readonly Dictionary<long, IReadOnlyList<StepRowModel>> runSteps = [];
    private IReadOnlyList<RunCardModel> runs = [];
    private IReadOnlyList<StepRowModel> steps = [];
    private ActivityMode mode = ActivityMode.Runs;
    private string search = "";
    private ActivityStatus? status;
    private string? actionFilter;
    private StepRowModel? selectedStep;
    private bool openedNewest;

    public ActivityModel(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        UndoSelectedCommand = new RelayCommand(UndoSelected, () => selectedStep?.CanUndo == true);
        UndoLastCommand = new RelayCommand(UndoLast);
        ExportCommand = new RelayCommand(Export);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        model.PropertyChanged += OnModelChanged;
        Reload();
    }

    public static IReadOnlyList<Choice<ActivityMode>> Modes { get; } =
        [new(ActivityMode.Runs, "By run"), new(ActivityMode.Steps, "All steps")];

    public static IReadOnlyList<Choice<ActivityStatus?>> Statuses { get; } =
    [
        new(null, "Any status"),
        .. Enum.GetValues<ActivityStatus>().Select(value => new Choice<ActivityStatus?>(value, value.ToString())),
    ];

    public static IReadOnlyList<Choice<string?>> ActionChoices { get; } =
        [new(null, "Any action"), .. Actions.Select(action => new Choice<string?>(action, action))];

    /// <summary>Asks where to save the spreadsheet; null when cancelled. Set by the screen.</summary>
    public Func<string?>? PickExportFile { get; set; }

    public IReadOnlyList<RunCardModel> Runs => runs;

    public IReadOnlyList<StepRowModel> Steps => steps;

    public bool ShowsRuns => mode == ActivityMode.Runs;

    public bool ShowsSteps => mode == ActivityMode.Steps;

    public bool ShowsEmptyRuns => ShowsRuns && runs.Count == 0;

    public long? FocusedRunId => model.FocusedRunId;

    public ActivityMode Mode
    {
        get => mode;
        set
        {
            if (Set(ref mode, value))
            {
                OnChanged(nameof(ShowsRuns));
                OnChanged(nameof(ShowsSteps));
                OnChanged(nameof(ShowsEmptyRuns));
            }
        }
    }

    public string Search
    {
        get => search;
        set
        {
            if (Set(ref search, value ?? ""))
            {
                ReloadSteps();
            }
        }
    }

    public ActivityStatus? Status
    {
        get => status;
        set
        {
            if (Set(ref status, value))
            {
                ReloadSteps();
            }
        }
    }

    public string? ActionFilter
    {
        get => actionFilter;
        set
        {
            if (Set(ref actionFilter, value))
            {
                ReloadSteps();
            }
        }
    }

    public StepRowModel? SelectedStep
    {
        get => selectedStep;
        set
        {
            if (Set(ref selectedStep, value))
            {
                OnChanged(nameof(SelectedMessage));
                UndoSelectedCommand.Refresh();
            }
        }
    }

    public string SelectedMessage => selectedStep is { Message.Length: > 0 } step ? step.Message : "";

    public RelayCommand UndoSelectedCommand { get; }

    public RelayCommand UndoLastCommand { get; }

    public RelayCommand ExportCommand { get; }

    public RelayCommand OpenLogFolderCommand { get; }

    public void Dispose() => model.PropertyChanged -= OnModelChanged;

    /// <summary>Reads runs and steps again (after something was done or undone).</summary>
    public void Reload()
    {
        IReadOnlyList<RunSummary> summaries = [];
        try
        {
            summaries = model.Organizer?.Store.Runs() ?? [];
        }
        catch (ActivityStoreException)
        {
            // Shown as an empty history; the model already reports a broken log.
        }

        if (!openedNewest && summaries.Count > 0)
        {
            // The latest run starts open, so "what just happened" is visible right away.
            openedNewest = true;
            expanded.Add(summaries[0].Id);
        }

        runSteps.Clear();
        foreach (var id in expanded)
        {
            LoadSteps(id);
        }

        runs = [.. summaries.Select(run => new RunCardModel(this, run))];
        OnChanged(nameof(Runs));
        OnChanged(nameof(ShowsEmptyRuns));
        ReloadSteps();
    }

    /// <summary>Saves the steps matching the current search and filters as a spreadsheet file, in the background.</summary>
    public void ExportCsv(string path) => model.ExportActivity(CurrentQuery(), path);

    internal bool IsExpanded(long id) => expanded.Contains(id);

    internal void SetExpanded(long id, bool on)
    {
        if (on && expanded.Add(id))
        {
            LoadSteps(id);
        }
        else if (!on)
        {
            expanded.Remove(id);
        }
    }

    internal IReadOnlyList<StepRowModel> StepsOf(long id) => runSteps.GetValueOrDefault(id, []);

    internal void UndoRun(long id) => model.UndoBatch(id);

    private ActivityQuery CurrentQuery() => new() { Search = search, Status = status, Action = actionFilter, Limit = 2_000 };

    private void LoadSteps(long id)
    {
        try
        {
            runSteps[id] = [.. (model.Organizer?.Store.RecordsInBatch(id) ?? []).Reverse().Select(record => new StepRowModel(record))];
        }
        catch (ActivityStoreException)
        {
            runSteps[id] = [];
        }
    }

    private void ReloadSteps()
    {
        var keep = selectedStep?.Record.Id;
        steps = [.. model.Records(CurrentQuery()).Select(record => new StepRowModel(record))];
        OnChanged(nameof(Steps));
        SelectedStep = keep is null ? null : steps.FirstOrDefault(step => step.Record.Id == keep);
    }

    private void UndoSelected()
    {
        if (selectedStep is { } step)
        {
            model.Undo(step.Record);
        }
    }

    private void UndoLast() => model.UndoLast();

    private void Export()
    {
        if (PickExportFile?.Invoke() is { Length: > 0 } path)
        {
            ExportCsv(path);
        }
    }

    private void OpenLogFolder()
    {
        if (model.Organizer?.Store.LogDirectory is { } folder)
        {
            ExplorerLauncher.OpenFolder(folder);
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.Recent):
                Reload();
                break;
            case nameof(AppModel.FocusedRunId):
                FocusRequestedRun();
                break;
        }
    }

    private void FocusRequestedRun()
    {
        if (model.FocusedRunId is not { } id)
        {
            return;
        }

        Mode = ActivityMode.Runs;
        expanded.Add(id);
        Reload();
        OnChanged(nameof(FocusedRunId));
    }
}
