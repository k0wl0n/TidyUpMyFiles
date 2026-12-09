using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>A watched folder's settings, a quick simulation, and the ready-made rules for it.</summary>
public sealed class FolderDetailModel : ObservableObject, IDisposable
{
    private readonly AppModel model;
    private readonly Action<WatchedFolder> commit;
    private readonly HashSet<string> ticked = [];
    private IReadOnlyList<SelectableTemplateModel> gallery = [];
    private WatchedFolder folder;
    private string path;
    private string? pathError;
    private bool simulating;
    private IReadOnlyList<PreviewItem> simulated = [];

    /// <param name="makeAllLive">Asks, then turns this folder's preview rules live (shared with the sidebar's menu).</param>
    public FolderDetailModel(AppModel model, WatchedFolder folder, Action<WatchedFolder> commit, Action<Guid> makeAllLive)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(folder);
        this.model = model;
        this.folder = folder;
        this.commit = commit;
        path = folder.DisplayPath;
        ChooseCommand = new RelayCommand(Choose);
        RunNowCommand = new RelayCommand(() => model.RunNow(this.folder));
        SimulateCommand = new RelayCommand(Simulate, () => !simulating);
        SendToPreviewCommand = new RelayCommand(SendToPreview);
        SelectAllCommand = new RelayCommand(SelectAll);
        DeselectAllCommand = new RelayCommand(DeselectAll);
        AddSelectedCommand = new RelayCommand(AddSelected, () => SelectedCount > 0);
        MakeAllLiveCommand = new RelayCommand(() => makeAllLive(this.folder.Id), () => HasPreviewRules);
        BuildGallery();
    }

    public Guid FolderId => folder.Id;

    /// <summary>The folder as last saved from (or loaded into) this screen.</summary>
    public WatchedFolder Saved => folder;

    public RelayCommand ChooseCommand { get; }

    public RelayCommand RunNowCommand { get; }

    public RelayCommand SimulateCommand { get; }

    public RelayCommand SendToPreviewCommand { get; }

    public RelayCommand SelectAllCommand { get; }

    public RelayCommand DeselectAllCommand { get; }

    public RelayCommand AddSelectedCommand { get; }

    public RelayCommand MakeAllLiveCommand { get; }

    /// <summary>Typed text is saved once it is a full path to a folder TidyUpMyFiles may use.</summary>
    public string Path
    {
        get => path;
        set
        {
            if (!Set(ref path, value ?? ""))
            {
                return;
            }

            PathError = !FolderPaths.IsLiteral(path) ? $@"Type a full folder path, like {PathTools.ForDisplay(@"~\Downloads")} or D:\Scans."
                : model.FolderRefusal(path);
            model.EditsIncomplete = PathError is not null;
            if (PathError is null)
            {
                Save(folder with { Path = FolderPaths.Stored(path) });
            }
        }
    }

    public string? PathError
    {
        get => pathError;
        private set => Set(ref pathError, value);
    }

    public bool Enabled
    {
        get => folder.Enabled;
        set => Save(folder with { Enabled = value });
    }

    public bool IncludeSubfolders
    {
        get => folder.IncludeSubfolders;
        set => Save(folder with { IncludeSubfolders = value });
    }

    public string RulesText =>
        $"{folder.Rules.Count.ToString(CultureInfo.CurrentCulture)} rule(s). Rules are checked top to bottom; the first match wins unless it says “continue matching”.";

    public bool Simulating
    {
        get => simulating;
        private set
        {
            if (Set(ref simulating, value))
            {
                SimulateCommand.Refresh();
            }
        }
    }

    public bool HasSimulated => simulated.Count > 0;

    public IReadOnlyList<MatchLine> SimulatedLines =>
        [.. simulated.Select(item => new MatchLine(System.IO.Path.GetFileName(item.File), $"{item.RuleName}: {item.Summary}"))];

    public string ReadyMadeTitle => $"Ready-made rules for {(FolderPaths.LastName(folder.DisplayPath) is { Length: > 0 } name ? name : folder.DisplayPath)}";

    public string ReadyMadeToolTip => folder.DisplayPath;

    public IReadOnlyList<SelectableTemplateModel> Gallery => gallery;

    public int SelectedCount => gallery.Count(card => card.IsSelected);

    public string SelectionText => $"{SelectedCount.ToString(CultureInfo.CurrentCulture)} selected";

    public string AddSelectedTitle => SelectedCount switch
    {
        0 => "Add Rules",
        1 => "Add 1 Rule",
        var count => $"Add {count.ToString(CultureInfo.CurrentCulture)} Rules",
    };

    public bool HasPreviewRules => folder.PreviewRuleCount > 0;

    public string MakeAllLiveTitle => $"Make All Live ({folder.PreviewRuleCount.ToString(CultureInfo.CurrentCulture)} in preview)";

    /// <summary>Takes in the folder as it is now in the rules (after this screen's save, or a change from elsewhere).</summary>
    public void Reload(WatchedFolder current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var pathChanged = current.Path != folder.Path;
        folder = current;
        if (pathChanged && pathError is null)
        {
            path = current.DisplayPath;
        }

        BuildGallery();
        OnChanged(string.Empty);
        MakeAllLiveCommand.Refresh();
        AddSelectedCommand.Refresh();
    }

    public void Dispose() => model.EditsIncomplete = false;

    private void Save(WatchedFolder updated)
    {
        if (updated.Equals(folder))
        {
            return;
        }

        folder = updated;
        commit(updated);
        OnChanged(nameof(Enabled));
        OnChanged(nameof(IncludeSubfolders));
        OnChanged(nameof(ReadyMadeTitle));
        OnChanged(nameof(ReadyMadeToolTip));
        BuildGallery();
        OnChanged(nameof(Gallery));
        SelectionChanged();
    }

    /// <summary>New cards for the folder as it is now; the ticks are kept by template id.</summary>
    private void BuildGallery() =>
        gallery = [.. Templates.All.Select(template => new SelectableTemplateModel(model, template, folder.Path, ticked, SelectionChanged))];

    private void SelectionChanged()
    {
        OnChanged(nameof(SelectedCount));
        OnChanged(nameof(SelectionText));
        OnChanged(nameof(AddSelectedTitle));
        AddSelectedCommand.Refresh();
    }

    private void SelectAll()
    {
        ticked.UnionWith(gallery.Where(card => !card.AddedHere).Select(card => card.Template.Id));
        RefreshTicks();
    }

    private void DeselectAll()
    {
        ticked.Clear();
        RefreshTicks();
    }

    private void RefreshTicks()
    {
        foreach (var card in gallery)
        {
            card.Refresh();
        }

        SelectionChanged();
    }

    private void AddSelected()
    {
        var chosen = gallery.Where(card => card.IsSelected).Select(card => card.Template).ToList();
        ticked.Clear();
        model.InstallMany(chosen, folder.Path);
        RefreshTicks();
    }

    private void Choose()
    {
        if (model.PickAllowedFolder(FolderPaths.IsLiteral(path) ? path : "~") is { } picked)
        {
            Path = PathTools.ForDisplay(picked);
        }
    }

    private async void Simulate()
    {
        Simulating = true;
        try
        {
            simulated = await model.SimulateAsync(folder);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            simulated = [];
        }
        finally
        {
            Simulating = false;
        }

        OnChanged(nameof(HasSimulated));
        OnChanged(nameof(SimulatedLines));
    }

    private void SendToPreview()
    {
        var waiting = model.Previews;
        model.Previews = [.. waiting, .. simulated.Where(item => !waiting.Any(existing => existing.Id == item.Id))];
    }
}
