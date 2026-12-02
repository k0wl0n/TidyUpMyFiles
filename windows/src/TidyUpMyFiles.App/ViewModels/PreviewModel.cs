using System.ComponentModel;
using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.App.ViewModels;

public enum PreviewGrouping
{
    Destination, Rule, Source, None,
}

public enum PreviewFilter
{
    All, Moves, Renames, Trash, NewFolders, Attention,
}

public enum PreviewStage
{
    Scanning, Empty, List,
}

/// <summary>A tile above the list: a count that also filters the list when pressed.</summary>
public sealed class PreviewChip(PreviewFilter filter, string value, string label, string glyph, string brushKey, bool active, Action select)
{
    public PreviewFilter Filter { get; } = filter;

    public string Value { get; } = value;

    public string Label { get; } = label;

    public string Glyph { get; } = glyph;

    public string BrushKey { get; } = brushKey;

    public bool Active { get; } = active;

    public string AccessibleName => $"{Value} {Label}";

    public string Help => $"Show only: {Label}";

    public RelayCommand SelectCommand { get; } = new(select);
}

/// <summary>One waiting item in the list: where it is now and exactly where it will be.</summary>
public sealed class PreviewRowModel : ObservableObject
{
    private readonly PreviewModel owner;

    internal PreviewRowModel(PreviewModel owner, PreviewDetail detail)
    {
        this.owner = owner;
        Detail = detail;
        Warnings = PreviewText.Warnings(detail);
        var verb = detail.MainStep?.Verb ?? "move";
        VerbTitle = PreviewText.VerbTitle(verb);
        VerbBrushKey = PreviewText.VerbBrushKey(verb);
        if (detail.FinalLocation is { } final)
        {
            ToFolder = PreviewText.Abbreviated(Path.GetDirectoryName(final) ?? final) + "\\";
            ToName = detail.NameChanges || verb == "archive" ? Path.GetFileName(final) : null;
        }
    }

    public PreviewDetail Detail { get; }

    public string Id => Detail.Id;

    public string FileName => Path.GetFileName(Detail.Item.File);

    public string RuleName => Detail.Item.RuleName;

    public string Meta => PreviewText.Meta(Detail);

    public string FromFolder => PreviewText.Abbreviated(Path.GetDirectoryName(Detail.Item.File) ?? "") + "\\";

    public string VerbTitle { get; }

    public string VerbBrushKey { get; }

    public bool GoesToTrash => Detail.GoesToTrash;

    public bool StaysPut => !Detail.GoesToTrash && Detail.FinalLocation is null;

    public bool HasDestination => !Detail.GoesToTrash && Detail.FinalLocation is not null;

    public string? ToFolder { get; }

    public string? ToName { get; }

    public IReadOnlyList<PreviewNote> Warnings { get; }

    public bool HasWarnings => Warnings.Count > 0;

    public bool IsSelected
    {
        get => owner.IsSelected(Id);
        set => owner.SetSelected(Id, value);
    }

    public bool IsFocused => owner.FocusedId == Id;

    public string SelectName => $"{(IsSelected ? "Deselect" : "Select")} {FileName}";

    public override string ToString() => $"{FileName}, {RuleName}";

    internal void RefreshState() => OnChanged(string.Empty);
}

/// <summary>A folded or open heading over the items that share a destination, rule or folder.</summary>
public sealed class PreviewGroupModel : ObservableObject
{
    private readonly PreviewModel owner;

    internal PreviewGroupModel(PreviewModel owner, PreviewGrouping grouping, string id, string title, string glyph, string? note,
        IReadOnlyList<PreviewRowModel> rows)
    {
        this.owner = owner;
        Key = $"{grouping}|{id}";
        Title = title;
        Glyph = glyph;
        Note = note;
        Rows = rows;
        ToggleCommand = new RelayCommand(ToggleCollapse);
    }

    /// <summary>What the folded state is remembered under, so it survives a rescan.</summary>
    public string Key { get; }

    public string Title { get; }

    public string Glyph { get; }

    public string? Note { get; }

    public IReadOnlyList<PreviewRowModel> Rows { get; }

    public int Count => Rows.Count;

    public string Summary => $"{Count} item(s) · {AppModel.FormatBytes(Rows.Sum(row => row.Detail.Size ?? 0))}";

    /// <summary>"a.png, b.svg, c.png … and 259 more" while folded.</summary>
    public string FoldedPreview
    {
        get
        {
            var names = string.Join(", ", Rows.Take(3).Select(row => row.FileName));
            return Count > 3 ? $"{names} … and {Count - 3} more" : names;
        }
    }

    public bool IsCollapsed => owner.IsCollapsed(Key);

    public string ChevronGlyph => IsCollapsed ? "" : "";

    public bool IsSelected
    {
        get => Rows.All(row => owner.IsSelected(row.Id));
        set => owner.SetGroupSelected(this, value);
    }

    public string AccessibleName => $"{Title}, {Count} items";

    public RelayCommand ToggleCommand { get; }

    public void ToggleCollapse() => owner.ToggleCollapse(this);

    public override string ToString() => AccessibleName;

    internal void RefreshState() => OnChanged(string.Empty);
}

/// <summary>The detail panel for the focused item.</summary>
public sealed class PreviewPanelModel
{
    internal PreviewPanelModel(PreviewModel owner, PreviewRowModel row)
    {
        Row = row;
        var detail = row.Detail;
        Sentence = PreviewText.Sentence(detail);
        Notes = PreviewText.Explanations(detail);
        Steps = [.. detail.Steps.Select(step => new PreviewStepLine(step.Index + 1, PreviewText.StepText(step), PreviewText.VerbBrushKey(step.Verb)))];
        if (detail.FinalLocation is { } final)
        {
            ToFolder = PreviewText.Abbreviated(Path.GetDirectoryName(final) ?? final) + "\\";
            ToName = Path.GetFileName(final);
        }

        ShowInExplorerCommand = new RelayCommand(() => ExplorerLauncher.Select(detail.Item.File));
        DiscardCommand = new RelayCommand(() => owner.Discard([detail.Item]));
        RunCommand = new RelayCommand(() => owner.Run([detail.Item]));
    }

    public PreviewRowModel Row { get; }

    public string FileName => Row.FileName;

    public string Meta => Row.Meta;

    public string FromFolder => Row.FromFolder;

    public string Sentence { get; }

    public bool GoesToTrash => Row.GoesToTrash;

    public bool HasDestination => Row.HasDestination;

    public string? ToFolder { get; }

    public string? ToName { get; }

    public bool NameChanges => Row.Detail.NameChanges;

    public IReadOnlyList<PreviewNote> Notes { get; }

    public IReadOnlyList<PreviewStepLine> Steps { get; }

    public bool ShowsSteps => Steps.Count > 1;

    public RelayCommand ShowInExplorerCommand { get; }

    public RelayCommand DiscardCommand { get; }

    public RelayCommand RunCommand { get; }
}

/// <summary>
/// Preview: waiting items as "from → to" journeys, grouped (and foldable), filterable, with approve or skip.
/// What the person folded, ticked or filtered survives a rescan.
/// </summary>
public sealed class PreviewModel : ObservableObject, IDisposable
{
    /// <summary>A list longer than this opens folded.</summary>
    internal const int FoldThreshold = 30;

    private readonly AppModel model;
    private readonly HashSet<string> selected = [];
    private readonly HashSet<string> collapsed = [];
    private readonly HashSet<PreviewGrouping> autoFolded = [];
    private IReadOnlyList<PreviewDetail> visible = [];
    private List<PreviewGroupModel> groups = [];
    private IReadOnlyList<object> entries = [];
    private IReadOnlyList<PreviewChip> chips = [];
    private PreviewPanelModel? panel;
    private PreviewFilter filter = PreviewFilter.All;
    private PreviewGrouping grouping = PreviewGrouping.Destination;
    private string search = "";
    private string? focusedId;
    private bool alwaysFold;

    public PreviewModel(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        SimulateAllCommand = new RelayCommand(model.SimulateAll, () => !model.Busy);
        ToggleCollapseAllCommand = new RelayCommand(ToggleCollapseAll, () => grouping != PreviewGrouping.None && groups.Count > 0);
        ToggleSelectAllCommand = new RelayCommand(ToggleSelectAll, () => visible.Count > 0);
        DiscardSelectedCommand = new RelayCommand(() => Discard(SelectedItems), () => selected.Count > 0);
        RunSelectedCommand = new RelayCommand(() => Run(SelectedItems), () => selected.Count > 0);
        RunAllCommand = new RelayCommand(RunAll, () => model.PreviewDetails.Count > 0);
        DismissGuideCommand = new RelayCommand(() => model.ScanFoundCount = null);
        model.PropertyChanged += OnModelChanged;
        Rebuild(detailsChanged: true);
    }

    public static IReadOnlyList<Choice<PreviewGrouping>> Groupings { get; } =
    [
        new(PreviewGrouping.Destination, "Destination"),
        new(PreviewGrouping.Rule, "Rule"),
        new(PreviewGrouping.Source, "Current folder"),
        new(PreviewGrouping.None, "No grouping"),
    ];

    public IReadOnlyList<PreviewGroupModel> Groups => groups;

    /// <summary>The list as shown: group headings, each followed by its items unless folded.</summary>
    public IReadOnlyList<object> Entries => entries;

    public IReadOnlyList<PreviewChip> Chips => chips;

    public PreviewPanelModel? Panel => panel;

    public string? FocusedId => panel?.Row.Id;

    public PreviewStage Stage => model.Previews.Count > 0 ? PreviewStage.List : model.Busy ? PreviewStage.Scanning : PreviewStage.Empty;

    public bool ShowsScanning => Stage == PreviewStage.Scanning;

    public bool ShowsEmpty => Stage == PreviewStage.Empty;

    public bool ShowsList => Stage == PreviewStage.List;

    public bool ShowsNoMatches => ShowsList && visible.Count == 0;

    public bool Inspecting => model.InspectingPreviews;

    public bool ShowsScanGuide => model.ScanFoundCount is not null && model.Previews.Count > 0;

    public string ScanGuideText => $"Scan finished — {model.ScanFoundCount} file(s) found. Nothing has moved yet.";

    public PreviewFilter Filter
    {
        get => filter;
        set
        {
            if (Set(ref filter, value))
            {
                Rebuild(detailsChanged: false);
            }
        }
    }

    public PreviewGrouping Grouping
    {
        get => grouping;
        set
        {
            if (Set(ref grouping, value))
            {
                Rebuild(detailsChanged: false);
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
                Rebuild(detailsChanged: false);
            }
        }
    }

    public object? SelectedEntry
    {
        get => entries.OfType<PreviewRowModel>().FirstOrDefault(row => row.IsFocused);
        set
        {
            if (value is PreviewRowModel row)
            {
                Focus(row.Id);
            }
        }
    }

    public int SelectedCount => selected.Count;

    public string SelectAllTitle => AllVisibleSelected ? "Select None" : $"Select All ({visible.Count})";

    public string CollapseAllTitle => AllCollapsed ? "Expand All" : "Collapse All";

    public string BottomText
    {
        get
        {
            var details = model.PreviewDetails;
            return selected.Count == 0
                ? $"{details.Count} items · {AppModel.FormatBytes(details.Sum(detail => detail.Size ?? 0))}. Click one for details."
                : $"{selected.Count} of {details.Count} selected";
        }
    }

    public string RunSelectedTitle => $"Run Selected ({selected.Count})";

    public string RunAllTitle => $"Run All ({model.PreviewDetails.Count})";

    public RelayCommand SimulateAllCommand { get; }

    public RelayCommand ToggleCollapseAllCommand { get; }

    public RelayCommand ToggleSelectAllCommand { get; }

    public RelayCommand DiscardSelectedCommand { get; }

    public RelayCommand RunSelectedCommand { get; }

    public RelayCommand RunAllCommand { get; }

    public RelayCommand DismissGuideCommand { get; }

    private bool AllVisibleSelected => visible.Count > 0 && visible.All(detail => selected.Contains(detail.Id));

    private bool AllCollapsed => groups.Count > 0 && groups.All(group => collapsed.Contains(group.Key));

    private IReadOnlyList<PreviewItem> SelectedItems =>
        [.. model.PreviewDetails.Where(detail => selected.Contains(detail.Id)).Select(detail => detail.Item)];

    internal bool IsSelected(string id) => selected.Contains(id);

    internal bool IsCollapsed(string key) => collapsed.Contains(key);

    internal void SetSelected(string id, bool on)
    {
        if (on ? selected.Add(id) : selected.Remove(id))
        {
            SelectionChanged();
        }
    }

    internal void SetGroupSelected(PreviewGroupModel group, bool on)
    {
        foreach (var row in group.Rows)
        {
            _ = on ? selected.Add(row.Id) : selected.Remove(row.Id);
        }

        SelectionChanged();
    }

    internal void ToggleCollapse(PreviewGroupModel group)
    {
        if (!collapsed.Remove(group.Key))
        {
            collapsed.Add(group.Key);
        }

        BuildEntries();
    }

    /// <summary>Runs the given items in the background; they leave the list.</summary>
    public void Run(IReadOnlyList<PreviewItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        model.Approve(items);
        if (!model.Busy)
        {
            return;
        }

        selected.ExceptWith(items.Select(item => item.Id));
        SelectionChanged();
    }

    public void RunAll() => Run([.. model.PreviewDetails.Select(detail => detail.Item)]);

    public void Discard(IReadOnlyList<PreviewItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        model.Discard(items);
        selected.ExceptWith(items.Select(item => item.Id));
        SelectionChanged();
    }

    /// <summary>Screenshot scenes: <c>preview-folded</c> folds even a short list, <c>preview-attention</c> shows only items needing a decision.</summary>
    internal void StageScene(string? scene)
    {
        if (scene == "preview-folded")
        {
            alwaysFold = true;
            Rebuild(detailsChanged: false);
        }
        else if (scene == "preview-attention")
        {
            Filter = PreviewFilter.Attention;
        }
    }

    public void Dispose() => model.PropertyChanged -= OnModelChanged;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.PreviewDetails):
                Rebuild(detailsChanged: true);
                break;
            case nameof(AppModel.Previews) or nameof(AppModel.Busy) or nameof(AppModel.ScanFoundCount) or nameof(AppModel.InspectingPreviews):
                RaiseState();
                break;
        }
    }

    private void Focus(string id)
    {
        if (panel?.Row.Id == id)
        {
            return;
        }

        focusedId = id;
        BuildPanel();
        foreach (var row in groups.SelectMany(group => group.Rows))
        {
            row.RefreshState();
        }
    }

    private void Rebuild(bool detailsChanged)
    {
        var details = model.PreviewDetails;
        if (detailsChanged)
        {
            if (details.Count == 0)
            {
                autoFolded.Clear();
            }

            selected.IntersectWith(details.Select(detail => detail.Id));
        }

        visible = [.. details.Where(Matches)];
        groups = BuildGroups();
        FoldBigListOnce(details.Count);
        BuildEntries();
        BuildPanel();
        RaiseState();
    }

    private bool Matches(PreviewDetail detail)
    {
        if (search.Length > 0
            && !(Path.GetFileName(detail.Item.File).Contains(search, StringComparison.OrdinalIgnoreCase)
                || detail.Item.RuleName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (detail.FinalLocation?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            return false;
        }

        return filter switch
        {
            PreviewFilter.Moves => detail.MainStep?.Verb == "move",
            PreviewFilter.Renames => detail.NameChanges,
            PreviewFilter.Trash => detail.GoesToTrash,
            PreviewFilter.NewFolders => detail.CreatesFolder,
            PreviewFilter.Attention => detail.HasConflict,
            _ => true,
        };
    }

    private List<PreviewGroupModel> BuildGroups()
    {
        List<(string Id, string Title, string Glyph, List<PreviewRowModel> Rows)> buckets = [];
        foreach (var detail in visible)
        {
            var (id, title, glyph) = GroupOf(detail);
            var index = buckets.FindIndex(candidate => candidate.Id == id);
            if (index < 0)
            {
                buckets.Add((id, title, glyph, []));
                index = buckets.Count - 1;
            }

            buckets[index].Rows.Add(new PreviewRowModel(this, detail));
        }

        return [.. buckets.Select(bucket => new PreviewGroupModel(this, grouping, bucket.Id, bucket.Title, bucket.Glyph,
            bucket.Rows.Any(row => row.Detail.CreatesFolder) ? "New folder" : null, bucket.Rows))];
    }

    private (string Id, string Title, string Glyph) GroupOf(PreviewDetail detail) => grouping switch
    {
        PreviewGrouping.Destination when detail.GoesToTrash => ("trash", "Recycle Bin", ""),
        PreviewGrouping.Destination when detail.DestinationFolder is { } folder => (folder, PreviewText.Abbreviated(folder), ""),
        PreviewGrouping.Destination => ("stay", "Stays where it is", ""),
        PreviewGrouping.Rule => (detail.Item.RuleName, detail.Item.RuleName, ""),
        PreviewGrouping.Source => (Path.GetDirectoryName(detail.Item.File) ?? "", PreviewText.Abbreviated(Path.GetDirectoryName(detail.Item.File) ?? ""), ""),
        _ => ("all", "All waiting items", ""),
    };

    /// <summary>A big list opens folded, once per kind of grouping; a rescan keeps whatever was unfolded or folded since.</summary>
    private void FoldBigListOnce(int count)
    {
        if (grouping == PreviewGrouping.None || count == 0 || !(count > FoldThreshold || alwaysFold) || !autoFolded.Add(grouping))
        {
            return;
        }

        collapsed.UnionWith(groups.Select(group => group.Key));
    }

    private void BuildEntries()
    {
        List<object> list = [];
        foreach (var group in groups)
        {
            if (grouping != PreviewGrouping.None)
            {
                list.Add(group);
            }

            if (grouping == PreviewGrouping.None || !group.IsCollapsed)
            {
                list.AddRange(group.Rows);
            }

            group.RefreshState();
        }

        entries = list;
        OnChanged(nameof(Entries));
        OnChanged(nameof(CollapseAllTitle));
        OnChanged(nameof(SelectedEntry));
        ToggleCollapseAllCommand.Refresh();
    }

    private void BuildPanel()
    {
        var rows = groups.SelectMany(group => group.Rows).ToList();
        var row = rows.Find(candidate => candidate.Id == focusedId) ?? rows.FirstOrDefault();
        focusedId = row?.Id;
        panel = row is null ? null : new PreviewPanelModel(this, row);
        OnChanged(nameof(Panel));
        OnChanged(nameof(FocusedId));
        OnChanged(nameof(SelectedEntry));
    }

    private void ToggleCollapseAll()
    {
        var keys = groups.Select(group => group.Key).ToList();
        if (AllCollapsed)
        {
            collapsed.ExceptWith(keys);
        }
        else
        {
            collapsed.UnionWith(keys);
        }

        BuildEntries();
    }

    private void ToggleSelectAll()
    {
        if (AllVisibleSelected)
        {
            selected.ExceptWith(visible.Select(detail => detail.Id));
        }
        else
        {
            selected.UnionWith(visible.Select(detail => detail.Id));
        }

        SelectionChanged();
    }

    private void SelectionChanged()
    {
        foreach (var group in groups)
        {
            group.RefreshState();
            foreach (var row in group.Rows)
            {
                row.RefreshState();
            }
        }

        RaiseState();
    }

    private void RaiseState()
    {
        var details = model.PreviewDetails;
        var newFolders = details
            .SelectMany(detail => detail.Steps.Where(step => step.CreatesFolder).Select(step => Path.GetDirectoryName(step.PlannedTo ?? "")))
            .Distinct()
            .Count();
        chips =
        [
            Chip(PreviewFilter.All, details.Count, "items waiting", "", "SectionRulesBrush"),
            Chip(PreviewFilter.Moves, details.Count(detail => detail.MainStep?.Verb == "move"), "to move", "", "SectionRulesBrush"),
            Chip(PreviewFilter.Renames, details.Count(detail => detail.NameChanges), "renamed", "", "SectionAiBrush"),
            Chip(PreviewFilter.Trash, details.Count(detail => detail.GoesToTrash), "to Recycle Bin", "", "SectionSmartTrashBrush"),
            Chip(PreviewFilter.NewFolders, newFolders, "new folders", "", "SectionActivityBrush"),
            Chip(PreviewFilter.Attention, details.Count(detail => detail.HasConflict), "need attention", "", "SectionPreviewBrush"),
        ];
        foreach (var name in new[]
        {
            nameof(Chips), nameof(Stage), nameof(ShowsScanning), nameof(ShowsEmpty), nameof(ShowsList), nameof(ShowsNoMatches), nameof(Inspecting),
            nameof(ShowsScanGuide), nameof(ScanGuideText), nameof(SelectedCount), nameof(SelectAllTitle), nameof(CollapseAllTitle),
            nameof(BottomText), nameof(RunSelectedTitle), nameof(RunAllTitle),
        })
        {
            OnChanged(name);
        }

        SimulateAllCommand.Refresh();
        ToggleSelectAllCommand.Refresh();
        DiscardSelectedCommand.Refresh();
        RunSelectedCommand.Refresh();
        RunAllCommand.Refresh();
    }

    private PreviewChip Chip(PreviewFilter target, int count, string label, string glyph, string brushKey) =>
        new(target, count.ToString(CultureInfo.CurrentCulture), label, glyph, brushKey, filter == target, () => Filter = target);
}
