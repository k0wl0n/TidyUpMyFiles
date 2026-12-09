using System.Collections.ObjectModel;
using System.ComponentModel;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>A line in the Rules sidebar: a folder heading or one of its rules.</summary>
public abstract class RulesRowModel(Guid folderId) : ObservableObject
{
    public Guid FolderId { get; } = folderId;

    public abstract Guid? RuleId { get; }
}

public sealed class FolderRowModel : RulesRowModel
{
    private WatchedFolder folder;

    public FolderRowModel(WatchedFolder folder, Action<Guid> makeAllLive)
        : base(folder.Id)
    {
        this.folder = folder;
        MakeAllLiveCommand = new RelayCommand(() => makeAllLive(FolderId), () => this.folder.PreviewRuleCount > 0);
    }

    public override Guid? RuleId => null;

    /// <summary>The right-click "Make All Live": asks, then turns the folder's preview rules live.</summary>
    public RelayCommand MakeAllLiveCommand { get; }

    /// <summary>The folder's own name, shown in bold ("Downloads").</summary>
    public string Name => FolderPaths.LastName(folder.DisplayPath) is { Length: > 0 } name ? name : folder.DisplayPath;

    /// <summary>The full Windows path, shown small under the name.</summary>
    public string Path => folder.DisplayPath;

    public bool Enabled => folder.Enabled;

    public string Glyph => folder.Enabled ? "" : "";

    public string AccessibleName => $"{folder.DisplayPath}, folder, {(folder.Enabled ? "watched" : "not watched")}";

    /// <summary>Screen readers read a list item's text from here.</summary>
    public override string ToString() => AccessibleName;

    internal void Update(WatchedFolder current)
    {
        folder = current;
        OnChanged(string.Empty);
        MakeAllLiveCommand.Refresh();
    }
}

public sealed class RuleRowModel : RulesRowModel
{
    private readonly RulesListModel list;
    private Rule rule;

    public RuleRowModel(Guid folderId, Rule rule, RulesListModel list)
        : base(folderId)
    {
        this.rule = rule;
        this.list = list;
        ToggleEnabledCommand = new RelayCommand(() => list.UpdateRule(FolderId, this.rule with { Enabled = !this.rule.Enabled }));
        ToggleModeCommand = new RelayCommand(() =>
            list.UpdateRule(FolderId, this.rule with { Mode = this.rule.Mode == RuleMode.Live ? RuleMode.Preview : RuleMode.Live }));
        MakeAllLiveCommand = new RelayCommand(() => list.MakeFolderLive(FolderId), () => list.FolderPreviewCount(FolderId) > 0);
    }

    public override Guid? RuleId => rule.Id;

    public string Name => rule.Name;

    public bool Enabled => rule.Enabled;

    public bool IsLive => rule.Mode == RuleMode.Live;

    public string ModeText => IsLive ? "Live" : "Preview";

    public string AccessibleName => $"{rule.Name}, {(rule.Enabled ? "on" : "off")}, {(IsLive ? "live" : "preview only")}";

    /// <summary>Screen readers read a list item's text from here.</summary>
    public override string ToString() => AccessibleName;

    public string ToggleEnabledTitle => rule.Enabled ? "Turn Off" : "Turn On";

    public string ToggleModeTitle => IsLive ? "Preview Only" : "Make Live";

    public RelayCommand ToggleEnabledCommand { get; }

    public RelayCommand ToggleModeCommand { get; }

    /// <summary>"Make All Live in Scans": the whole folder, from any of its rules.</summary>
    public string MakeAllLiveTitle => $"Make All Live in {list.FolderName(FolderId)}";

    public RelayCommand MakeAllLiveCommand { get; }

    internal void Update(Rule current)
    {
        rule = current;
        OnChanged(string.Empty);
        MakeAllLiveCommand.Refresh();
    }
}

/// <summary>
/// The Rules screen: watched folders with their rules on the left; on the right a rule's editor, a folder's settings,
/// or the ready-made rule gallery when nothing is selected. Every change goes through <see cref="AppModel.Config"/>.
/// </summary>
public sealed class RulesListModel : ObservableObject, IDisposable
{
    private readonly AppModel model;
    private (Guid Folder, Guid? Rule)? selection;
    private (string FolderPath, string? RuleName)? selectionNames;
    private RulesRowModel? selectedRow;
    private object? detail;
    private string? galleryTarget;
    private bool syncing;

    public RulesListModel(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        AddFolderCommand = new RelayCommand(model.AddFolder);
        AddRuleCommand = new RelayCommand(AddRule, () => selection is not null);
        RemoveCommand = new RelayCommand(RemoveSelected, () => selection is not null);
        MoveUpCommand = new RelayCommand(() => MoveSelected(-1), () => selection is { Rule: not null });
        MoveDownCommand = new RelayCommand(() => MoveSelected(1), () => selection is { Rule: not null });
        SimulateAllCommand = new RelayCommand(model.SimulateAll, () => model.Config.Folders.Count > 0);
        TemplatesMenu = new MenuSource(BuildTemplatesMenu);
        GalleryTargetMenu = new MenuSource(BuildGalleryTargetMenu);
        model.PropertyChanged += OnModelChanged;
        Sync();
        if (model.FolderToSelect is { } wanted)
        {
            SelectFolder(wanted);
        }
    }

    public ObservableCollection<RulesRowModel> Rows { get; } = [];

    public RelayCommand AddFolderCommand { get; }

    public RelayCommand AddRuleCommand { get; }

    public RelayCommand RemoveCommand { get; }

    public RelayCommand MoveUpCommand { get; }

    public RelayCommand MoveDownCommand { get; }

    public RelayCommand SimulateAllCommand { get; }

    public MenuSource TemplatesMenu { get; }

    public MenuSource GalleryTargetMenu { get; }

    /// <summary>Shown above the folders when rules.yaml lists one twice.</summary>
    public string? RepeatedFoldersWarning => model.RepeatedFoldersWarning;

    public bool HasNoFolders => model.Config.Folders.Count == 0;

    /// <summary>Asked before a whole folder is removed (the view shows a dialog); null removes without asking.</summary>
    public Func<string, bool>? ConfirmRemoveFolder { get; set; }

    /// <summary>Asked before a folder's preview rules turn live (the view shows a dialog); null never turns them live.</summary>
    public Func<string, bool>? ConfirmMakeAllLive { get; set; }

    /// <summary>Bound to the sidebar's selection.</summary>
    public RulesRowModel? SelectedRow
    {
        get => selectedRow;
        set
        {
            if (syncing || ReferenceEquals(selectedRow, value))
            {
                return;
            }

            Select(value is null ? null : (value.FolderId, value.RuleId));
        }
    }

    /// <summary>What the right side shows: a <see cref="RuleEditorModel"/>, a <see cref="FolderDetailModel"/>, or this model (the gallery).</summary>
    public object? Detail
    {
        get => detail;
        private set
        {
            if (ReferenceEquals(detail, value))
            {
                return;
            }

            (detail as IDisposable)?.Dispose();
            detail = value;
            OnChanged();
            OnChanged(nameof(Shown));
            OnChanged(nameof(Editor));
            OnChanged(nameof(FolderDetail));
        }
    }

    /// <summary>The right side's content: the selected rule or folder, else this model (the gallery).</summary>
    public object Shown => detail ?? this;

    public RuleEditorModel? Editor => detail as RuleEditorModel;

    public FolderDetailModel? FolderDetail => detail as FolderDetailModel;

    public bool IsFolderSelected => selection is { Rule: null };

    public string? SelectedFolderPath => SelectedFolder?.Path;

    // Gallery (shown when nothing is selected)

    public string GalleryTargetTitle => $"Add to: {(galleryTarget is null ? "usual folder" : PathTools.WithNativeSeparators(galleryTarget))}";

    public string GalleryText => galleryTarget is { } target
        ? $"Each Add puts the rule in {PathTools.WithNativeSeparators(target)}. A rule can be used in as many folders as you like."
        : "Each rule goes to the folder it's made for. Use “Add to” to put rules in another folder — a rule can be in several folders.";

    public IReadOnlyList<TemplateCardModel> Gallery => [.. Templates.All.Select(template => new TemplateCardModel(model, template, galleryTarget))];

    private WatchedFolder? SelectedFolder => selection is { } selected ? FolderById(selected.Folder) : null;

    public void SelectFolder(Guid folderId) => Select((folderId, null));

    public void SelectRule(Guid folderId, Guid ruleId) => Select((folderId, ruleId));

    /// <summary>A new rule in the selected folder ("New rule": images to ~\Pictures, in preview mode), then opens it.</summary>
    public void AddRule()
    {
        if (SelectedFolder is not { } folder)
        {
            return;
        }

        var rule = new Rule("New rule", new Condition.All([new Condition.Kind(FileKind.Image)]),
            [new RuleAction.Move(@"~\Pictures", true, ConflictPolicy.Rename)]);
        ReplaceFolder(folder with { Rules = [.. folder.Rules, rule] });
        SelectRule(folder.Id, rule.Id);
    }

    /// <summary>Removes the selected rule (its folder is then selected) or the selected folder with its rules.</summary>
    public void RemoveSelected()
    {
        if (selection is not { } selected || FolderById(selected.Folder) is not { } folder)
        {
            return;
        }

        if (selected.Rule is { } ruleId)
        {
            ReplaceFolder(folder with { Rules = [.. folder.Rules.Where(rule => rule.Id != ruleId)] });
            SelectFolder(folder.Id);
        }
        else
        {
            if (ConfirmRemoveFolder is { } confirm
                && !confirm($"Stop watching {folder.DisplayPath} and remove its {folder.Rules.Count} rule(s)? The files in it stay where they are."))
            {
                return;
            }

            Select(null);
            model.Config = model.Config with { Folders = [.. model.Config.Folders.Where(existing => existing.Id != folder.Id)] };
        }
    }

    /// <summary>Moves the selected rule up (-1, higher priority) or down (1) within its folder.</summary>
    public void MoveSelected(int offset)
    {
        if (selection is not { Rule: { } ruleId } selected || FolderById(selected.Folder) is not { } folder)
        {
            return;
        }

        var rules = folder.Rules.ToList();
        var index = rules.FindIndex(rule => rule.Id == ruleId);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= rules.Count)
        {
            return;
        }

        (rules[index], rules[target]) = (rules[target], rules[index]);
        ReplaceFolder(folder with { Rules = [.. rules] });
    }

    /// <summary>Asks <see cref="ConfirmMakeAllLive"/>, then turns the folder's enabled preview rules live.</summary>
    public void MakeFolderLive(Guid folderId)
    {
        if (FolderById(folderId) is not { PreviewRuleCount: > 0 } folder
            || ConfirmMakeAllLive is not { } confirm
            || !confirm(AppModel.MakeAllLiveQuestion(folder.PreviewRuleCount, folder.DisplayPath)))
        {
            return;
        }

        model.MakeFolderLive(folderId);
    }

    internal int FolderPreviewCount(Guid folderId) => FolderById(folderId)?.PreviewRuleCount ?? 0;

    internal string FolderName(Guid folderId) => FolderById(folderId) is { } folder
        ? FolderPaths.LastName(folder.DisplayPath) is { Length: > 0 } name ? name : folder.DisplayPath
        : "";

    /// <summary>Saves one rule (matched by its id) into its folder.</summary>
    public void UpdateRule(Guid folderId, Rule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (FolderById(folderId) is not { } folder)
        {
            return;
        }

        var rules = folder.Rules.ToArray();
        var index = Array.FindIndex(rules, existing => existing.Id == rule.Id);
        if (index < 0)
        {
            return;
        }

        rules[index] = rule;
        ReplaceFolder(folder with { Rules = rules });
    }

    /// <summary>Screenshot scenes: "rules-folder" opens the last folder, "rule-editor" and "rule-live" a rule (by name, or the first).</summary>
    public void StageScene(string? scene, string? wantedRule)
    {
        if (scene == "rules-folder" && model.Config.Folders is [.., var last])
        {
            SelectFolder(last.Id);
            return;
        }

        if (scene is not ("rule-editor" or "rule-live"))
        {
            return;
        }

        foreach (var folder in model.Config.Folders)
        {
            if (folder.Rules.FirstOrDefault(rule => wantedRule is null || rule.Name == wantedRule) is { } rule)
            {
                SelectRule(folder.Id, rule.Id);
                if (scene == "rule-live" && Editor is { } editor)
                {
                    // Screenshot mode never saves, so this only changes how the editor looks.
                    editor.IsLive = true;
                }

                return;
            }
        }
    }

    public void Dispose()
    {
        model.PropertyChanged -= OnModelChanged;
        (detail as IDisposable)?.Dispose();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.Config):
                Sync();
                break;
            case nameof(AppModel.RepeatedFoldersWarning):
                OnChanged(nameof(RepeatedFoldersWarning));
                break;
            case nameof(AppModel.FolderToSelect) when model.FolderToSelect is { } wanted:
                SelectFolder(wanted);
                break;
            case nameof(AppModel.Settings):
                Editor?.Refresh();
                break;
        }
    }

    private void Select((Guid Folder, Guid? Rule)? wanted)
    {
        selection = wanted;
        RememberSelectionNames();
        ShowSelection();
    }

    /// <summary>Brings the rows, the selection and the right side up to date with the rules.</summary>
    private void Sync()
    {
        var folders = model.Config.Folders;
        var keys = folders.SelectMany(folder => new (Guid, Guid?)[] { (folder.Id, null) }
            .Concat(folder.Rules.Select(rule => (folder.Id, (Guid?)rule.Id)))).ToList();
        syncing = true;
        try
        {
            if (keys.SequenceEqual(Rows.Select(row => (row.FolderId, row.RuleId))))
            {
                var index = 0;
                foreach (var folder in folders)
                {
                    ((FolderRowModel)Rows[index++]).Update(folder);
                    foreach (var rule in folder.Rules)
                    {
                        ((RuleRowModel)Rows[index++]).Update(rule);
                    }
                }
            }
            else
            {
                Rows.Clear();
                foreach (var folder in folders)
                {
                    Rows.Add(new FolderRowModel(folder, MakeFolderLive));
                    foreach (var rule in folder.Rules)
                    {
                        Rows.Add(new RuleRowModel(folder.Id, rule, this));
                    }
                }
            }
        }
        finally
        {
            syncing = false;
        }

        // Rules reloaded from rules.yaml get new ids: find the same folder and rule again by path and name.
        if (selection is { } selected && !Exists(selected) && selectionNames is { } names)
        {
            var folder = folders.FirstOrDefault(candidate => candidate.Path == names.FolderPath);
            var rule = names.RuleName is null ? null : folder?.Rules.FirstOrDefault(candidate => candidate.Name == names.RuleName);
            selection = folder is null ? null : (folder.Id, rule?.Id);
        }

        OnChanged(nameof(HasNoFolders));
        OnChanged(nameof(Gallery));
        SimulateAllCommand.Refresh();
        ShowSelection();
    }

    private void ShowSelection()
    {
        if (selection is { } selected && !Exists(selected))
        {
            selection = selected.Rule is null || FolderById(selected.Folder) is null ? null : (selected.Folder, null);
        }

        var row = selection is { } current ? Rows.FirstOrDefault(row => row.FolderId == current.Folder && row.RuleId == current.Rule) : null;
        if (!ReferenceEquals(selectedRow, row))
        {
            selectedRow = row;
            OnChanged(nameof(SelectedRow));
        }

        Detail = DetailFor(selection);
        RememberSelectionNames();
        OnChanged(nameof(IsFolderSelected));
        OnChanged(nameof(SelectedFolderPath));
        AddRuleCommand.Refresh();
        RemoveCommand.Refresh();
        MoveUpCommand.Refresh();
        MoveDownCommand.Refresh();
    }

    /// <summary>Keeps the open editor while it shows the rule as saved; anything changed elsewhere opens fresh.</summary>
    private object? DetailFor((Guid Folder, Guid? Rule)? wanted)
    {
        if (wanted is not { } selected || FolderById(selected.Folder) is not { } folder)
        {
            return null;
        }

        if (selected.Rule is { } ruleId)
        {
            var rule = folder.Rules.First(candidate => candidate.Id == ruleId);
            if (detail is RuleEditorModel editor && editor.RuleId == ruleId && editor.Saved.Equals(rule))
            {
                editor.FolderChanged();
                return editor;
            }

            return new RuleEditorModel(model, folder, rule, updated => UpdateRule(folder.Id, updated), MakeFolderLive);
        }

        // Reloaded rules get new ids; the same folder keeps its page (and its ticks).
        if (detail is FolderDetailModel folderDetail
            && (folderDetail.FolderId == folder.Id || (FolderById(folderDetail.FolderId) is null && folderDetail.Saved.Path == folder.Path)))
        {
            // Equals ignores ids, so a page carried over from before a reload takes in the new id here too.
            if (!folderDetail.Saved.Equals(folder) || folderDetail.FolderId != folder.Id)
            {
                folderDetail.Reload(folder);
            }

            return folderDetail;
        }

        return new FolderDetailModel(model, folder, ReplaceFolder, MakeFolderLive);
    }

    private void RememberSelectionNames()
    {
        if (selection is { } selected && FolderById(selected.Folder) is { } folder)
        {
            var rule = selected.Rule is { } ruleId ? folder.Rules.FirstOrDefault(candidate => candidate.Id == ruleId) : null;
            selectionNames = (folder.Path, rule?.Name);
        }
    }

    private bool Exists((Guid Folder, Guid? Rule) wanted) =>
        FolderById(wanted.Folder) is { } folder && (wanted.Rule is not { } ruleId || folder.Rules.Any(rule => rule.Id == ruleId));

    private WatchedFolder? FolderById(Guid id) => model.Config.Folders.FirstOrDefault(folder => folder.Id == id);

    private void ReplaceFolder(WatchedFolder updated)
    {
        var folders = model.Config.Folders.ToArray();
        var index = Array.FindIndex(folders, folder => folder.Id == updated.Id);
        if (index < 0)
        {
            return;
        }

        folders[index] = updated;
        model.Config = model.Config with { Folders = folders };
    }

    private List<MenuEntry> BuildTemplatesMenu()
    {
        List<MenuEntry> entries = [];
        if (SelectedFolder is { } folder)
        {
            // Ready-made rules go to the selected folder, whatever their usual folder is.
            entries.Add(MenuEntry.Header($"Add to {folder.DisplayPath}"));
            foreach (var template in Templates.All)
            {
                var added = model.IsInstalled(template, folder.Path);
                entries.Add(new MenuEntry(added ? $"{template.Title} ✓" : template.Title, () => model.Install(template, folder.Path), Enabled: !added));
            }
        }
        else
        {
            entries.AddRange(Templates.All.Select(template =>
                new MenuEntry(template.Title, Children: TemplateStyle.AddToFolderEntries(model, template))));
        }

        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Add All Recommended", model.InstallRecommended, Enabled: model.MissingRecommendedCount > 0));
        return entries;
    }

    private List<MenuEntry> BuildGalleryTargetMenu()
    {
        List<MenuEntry> entries = [new("Each rule's usual folder", () => SetGalleryTarget(null), Checked: galleryTarget is null)];
        if (model.Config.Folders.Count > 0)
        {
            entries.Add(MenuEntry.Header("Your folders"));
            entries.AddRange(model.Config.Folders.Select(folder =>
                new MenuEntry(folder.DisplayPath, () => SetGalleryTarget(folder.Path), Checked: galleryTarget == folder.Path)));
        }

        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Another Folder…", () =>
        {
            if (model.PickFolderForRules() is { } path)
            {
                SetGalleryTarget(path);
            }
        }));
        return entries;
    }

    private void SetGalleryTarget(string? target)
    {
        galleryTarget = target;
        OnChanged(nameof(GalleryTargetTitle));
        OnChanged(nameof(GalleryText));
        OnChanged(nameof(Gallery));
    }
}
