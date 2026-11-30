using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>A destination folder (move, copy, zip, extract, shortcut) with its options.</summary>
public sealed class DestinationFieldsModel : FieldsModel
{
    private string destination;
    private readonly string storedDestination;
    private readonly string shownAtStart;
    private bool createFolders;
    private ConflictPolicy policy;

    public DestinationFieldsModel(
        string destination, bool? createFolders, ConflictPolicy? policy, string placeholder, string accessibleName, string? note,
        bool showsTokenHint, IEditorHost host)
        : base(host)
    {
        // Shown as a full Windows path; a rule left alone keeps what rules.yaml says, an edited one is stored with ~ again.
        storedDestination = destination;
        this.destination = PathTools.ForDisplay(destination);
        shownAtStart = this.destination;
        this.createFolders = createFolders ?? true;
        this.policy = policy ?? ConflictPolicy.Rename;
        ShowsCreateFolders = createFolders is not null;
        ShowsPolicy = policy is not null;
        Placeholder = placeholder;
        AccessibleName = accessibleName;
        Note = note;
        ShowsTokenHint = showsTokenHint;
        ChooseCommand = new RelayCommand(Choose);
        Error = Refusal(destination);
    }

    public string Placeholder { get; }

    public string AccessibleName { get; }

    public string? Note { get; }

    public bool ShowsCreateFolders { get; }

    public bool ShowsPolicy { get; }

    public bool ShowsTokenHint { get; }

    public RelayCommand ChooseCommand { get; }

    /// <summary>Typed text is checked when it is a plain folder; an off-limits one shows why and is not saved.</summary>
    public string Destination
    {
        get => destination;
        set
        {
            if (!Set(ref destination, value ?? ""))
            {
                return;
            }

            Error = Refusal(destination);
            Host.Changed();
        }
    }

    /// <summary>What goes into rules.yaml: the original text when untouched, else the typed path with the home folder as <c>~</c>.</summary>
    public string StoredDestination =>
        destination == shownAtStart ? storedDestination : FolderPaths.Stored(destination);

    public bool CreateFolders
    {
        get => createFolders;
        set => Edit(ref createFolders, value);
    }

    public ConflictPolicy Policy
    {
        get => policy;
        set => Edit(ref policy, value);
    }

    public void Choose()
    {
        var start = FolderPaths.IsLiteral(destination) ? destination : PathTools.HomeDirectory;
        if (Host.PickFolder(start) is { } picked)
        {
            Destination = PathTools.ForDisplay(picked);
        }
    }

    private string? Refusal(string text) => FolderPaths.IsLiteral(text) ? Host.FolderRefusal(text) : null;
}

public sealed class RenameFieldsModel(string pattern, ConflictPolicy policy, IEditorHost host) : FieldsModel(host)
{
    private string pattern = pattern;
    private ConflictPolicy policy = policy;

    public string Pattern
    {
        get => pattern;
        set => Edit(ref this.pattern, value ?? "");
    }

    public ConflictPolicy Policy
    {
        get => policy;
        set => Edit(ref this.policy, value);
    }
}

/// <summary>Steps with nothing to fill in (Recycle Bin, open): just a line saying what happens.</summary>
public sealed class NoteFieldsModel(string note, IEditorHost host) : FieldsModel(host)
{
    public string Note { get; } = note;
}

public sealed class ShortcutFieldsModel(string name, IEditorHost host) : FieldsModel(host)
{
    private string name = name;

    public string Name
    {
        get => name;
        set => Edit(ref this.name, value ?? "");
    }

    public string Note { get; } = "Shortcuts are a Mac feature; this step is skipped on Windows";
}

public sealed class ShellFieldsModel(string script, IEditorHost host) : FieldsModel(host)
{
    private string script = script;

    public string Script
    {
        get => script;
        set => Edit(ref this.script, value ?? "");
    }

    public string Note => Host.ShellAllowed
        ? "Scripts run in PowerShell and can change or delete anything your account can; they can't be undone. The item's path is in $env:TIDYUP_FILE."
        : "Scripts run in PowerShell and are off. Turn them on in General if you trust this rule; until then this step is skipped.";
}
