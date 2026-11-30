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
    private WatchedFolder folder;
    private string path;
    private string? pathError;
    private bool simulating;
    private IReadOnlyList<PreviewItem> simulated = [];

    public FolderDetailModel(AppModel model, WatchedFolder folder, Action<WatchedFolder> commit)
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
    }

    public Guid FolderId => folder.Id;

    /// <summary>The folder as last saved from (or loaded into) this screen.</summary>
    public WatchedFolder Saved => folder;

    public RelayCommand ChooseCommand { get; }

    public RelayCommand RunNowCommand { get; }

    public RelayCommand SimulateCommand { get; }

    public RelayCommand SendToPreviewCommand { get; }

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

    public string ReadyMadeTitle => $"Ready-made rules for {folder.DisplayPath}";

    public IReadOnlyList<TemplateCardModel> Gallery => [.. Templates.All.Select(template => new TemplateCardModel(model, template, folder.Path))];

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

        OnChanged(string.Empty);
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
        OnChanged(nameof(Gallery));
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
