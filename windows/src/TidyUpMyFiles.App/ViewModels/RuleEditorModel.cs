using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>One file in the editor's live preview.</summary>
public sealed record MatchLine(string FileName, string Summary);

/// <summary>
/// Edits one rule. Every change is saved straight away through <c>commit</c> (the app's debounced save), unless a field
/// has an error; the live preview then looks again at what matches.
/// </summary>
public sealed class RuleEditorModel : ObservableObject, IEditorHost, IDisposable
{
    private const int MatchesShown = 40;

    private readonly AppModel model;
    private readonly Action<Rule> commit;
    private readonly string? templateId;
    private string name;
    private bool enabled;
    private RuleMode mode;
    private bool continueMatching;
    private bool allowOverwrite;
    private IReadOnlyList<PreviewItem> matches = [];
    private bool loadingMatches;
    private CancellationTokenSource? matchesCancel;

    /// <param name="makeAllLive">Asks, then turns the folder's preview rules live; null hides that offer.</param>
    public RuleEditorModel(AppModel model, WatchedFolder folder, Rule rule, Action<Rule> commit, Action<Guid>? makeAllLive = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(rule);
        this.model = model;
        this.commit = commit;
        FolderId = folder.Id;
        FolderPath = folder.DisplayPath;
        RuleId = rule.Id;
        templateId = rule.TemplateId;
        name = rule.Name;
        enabled = rule.Enabled;
        mode = rule.Mode;
        continueMatching = rule.ContinueMatching;
        allowOverwrite = rule.AllowOverwrite;
        Saved = rule;
        Condition = new ConditionRootModel(rule.Condition, this);
        Actions = new ActionListModel(rule.Actions, this);
        AlsoUseInMenu = new MenuSource(() =>
            [.. OtherFolders.Select(other => new MenuEntry(other.DisplayPath, () => model.CopyRule(Build(), other)))]);
        RunMatchesCommand = new RelayCommand(() => model.Approve(matches));
        MakeAllLiveCommand = new RelayCommand(() => makeAllLive?.Invoke(FolderId), () => makeAllLive is not null && HasFolderPreviewRules);
        RefreshMatches();
    }

    public Guid FolderId { get; }

    public string FolderPath { get; }

    public Guid RuleId { get; }

    /// <summary>The rule as last saved from (or loaded into) this editor.</summary>
    public Rule Saved { get; private set; }

    public ConditionRootModel Condition { get; }

    public ActionListModel Actions { get; }

    public MenuSource AlsoUseInMenu { get; }

    public RelayCommand MakeAllLiveCommand { get; }

    /// <summary>Whether this rule's folder still has rules in preview (this one included), so "Make All Live" is offered.</summary>
    public bool HasFolderPreviewRules => CurrentFolder?.PreviewRuleCount > 0;

    public string FolderPreviewText
    {
        get
        {
            var count = CurrentFolder?.PreviewRuleCount ?? 0;
            var place = FolderPaths.LastName(FolderPath) is { Length: > 0 } name ? name : FolderPath;
            return count == 1 ? $"1 rule in {place} is in preview" : $"{count.ToString(CultureInfo.CurrentCulture)} rules in {place} are in preview";
        }
    }

    private WatchedFolder? CurrentFolder => model.Config.Folders.FirstOrDefault(folder => folder.Id == FolderId);

    /// <summary>Other rules in the folder changed: update the preview count.</summary>
    public void FolderChanged()
    {
        OnChanged(nameof(HasFolderPreviewRules));
        OnChanged(nameof(FolderPreviewText));
        MakeAllLiveCommand.Refresh();
    }

    public RelayCommand RunMatchesCommand { get; }

    public bool ShellAllowed => model.Settings.AllowShellScripts;

    public string Name
    {
        get => name;
        set => Edit(ref name, value ?? "");
    }

    public bool Enabled
    {
        get => enabled;
        set => Edit(ref enabled, value);
    }

    public bool IsLive
    {
        get => mode == RuleMode.Live;
        set
        {
            if (Set(ref mode, value ? RuleMode.Live : RuleMode.Preview, nameof(IsLive)))
            {
                OnChanged(nameof(IsPreview));
                Changed();
            }
        }
    }

    public bool IsPreview
    {
        get => !IsLive;
        set => IsLive = !value;
    }

    public bool ContinueMatching
    {
        get => continueMatching;
        set => Edit(ref continueMatching, value);
    }

    public bool AllowOverwrite
    {
        get => allowOverwrite;
        set => Edit(ref allowOverwrite, value);
    }

    public string WatchingText => $"Watching {FolderPath}";

    public bool HasOtherFolders => OtherFolders.Any();

    public bool LoadingMatches
    {
        get => loadingMatches;
        private set => Set(ref loadingMatches, value);
    }

    public bool HasMatches => matches.Count > 0;

    public bool ShowsNoMatches => !loadingMatches && matches.Count == 0;

    public string NoMatchesText => $"No items in {FolderPath} match right now.";

    public IReadOnlyList<MatchLine> MatchLines =>
        [.. matches.Take(MatchesShown).Select(item => new MatchLine(Path.GetFileName(item.File), item.Summary))];

    public string? MoreMatchesText => matches.Count > MatchesShown
        ? $"…and {(matches.Count - MatchesShown).ToString(CultureInfo.CurrentCulture)} more"
        : null;

    public string RunMatchesTitle => $"Run This Rule on These {matches.Count.ToString(CultureInfo.CurrentCulture)} Item(s)";

    private IEnumerable<WatchedFolder> OtherFolders => model.Config.Folders.Where(folder => folder.Id != FolderId);

    public Rule Build() => new(name, Condition.Build(), Actions.Build(), enabled, mode, continueMatching, allowOverwrite, templateId)
    {
        Id = RuleId,
    };

    public void Changed()
    {
        if (Condition is null || Actions is null)
        {
            return;
        }

        // A field waiting for a fix holds the save, so the running rules keep the last good version.
        model.EditsIncomplete = Condition.HasErrors || Actions.HasErrors;
        if (model.EditsIncomplete)
        {
            return;
        }

        var rule = Build();
        if (rule.Equals(Saved))
        {
            return;
        }

        Saved = rule;
        commit(rule);
        RefreshMatches();
    }

    public string? PickFolder(string startingAt) => model.PickAllowedFolder(startingAt);

    public string? FolderRefusal(string path) => model.FolderRefusal(path);

    /// <summary>The list of other folders and the script note follow the app's state.</summary>
    public void Refresh()
    {
        OnChanged(nameof(HasOtherFolders));
        OnChanged(nameof(ShellAllowed));
    }

    public void Dispose()
    {
        model.EditsIncomplete = false;
        matchesCancel?.Cancel();
        matchesCancel?.Dispose();
        matchesCancel = null;
    }

    private void Edit<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string propertyName = "")
    {
        if (Set(ref field, value, propertyName))
        {
            if (propertyName == nameof(AllowOverwrite))
            {
                OnChanged(nameof(ShowsOverwriteNote));
            }

            Changed();
        }
    }

    public bool ShowsOverwriteNote => allowOverwrite;

    /// <summary>Waits a moment so typing doesn't start a scan per key, then simulates this rule alone (nothing moves).</summary>
    private async void RefreshMatches()
    {
        matchesCancel?.Cancel();
        matchesCancel?.Dispose();
        var cancel = new CancellationTokenSource();
        matchesCancel = cancel;
        var token = cancel.Token;
        LoadingMatches = true;
        UpdateMatchProperties();
        try
        {
            await Task.Delay(300, token);
            var folder = model.Config.Folders.FirstOrDefault(candidate => candidate.Id == FolderId);
            IReadOnlyList<PreviewItem> found = folder is null ? [] : await model.SimulateAsync(folder, Saved);
            if (token.IsCancellationRequested)
            {
                return;
            }

            matches = found;
            LoadingMatches = false;
            UpdateMatchProperties();
        }
        catch (OperationCanceledException)
        {
            // A newer edit started its own look.
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                matches = [];
                LoadingMatches = false;
                UpdateMatchProperties();
            }
        }
    }

    private void UpdateMatchProperties()
    {
        OnChanged(nameof(HasMatches));
        OnChanged(nameof(ShowsNoMatches));
        OnChanged(nameof(MatchLines));
        OnChanged(nameof(MoreMatchesText));
        OnChanged(nameof(RunMatchesTitle));
    }
}
