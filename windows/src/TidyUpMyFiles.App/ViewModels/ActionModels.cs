using System.Collections.ObjectModel;
using System.Globalization;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.ViewModels;

public enum ActionType
{
    Move, Copy, Rename, AddTags, RemoveTags, SetColor, Trash, Open, Archive, Extract, Alias, Shortcut, Shell,
}

/// <summary>"Do, in order": the rule's steps, which can be added, reordered and removed.</summary>
public sealed class ActionListModel : ObservableObject
{
    private readonly IEditorHost host;

    public ActionListModel(IEnumerable<RuleAction> actions, IEditorHost host)
    {
        ArgumentNullException.ThrowIfNull(actions);
        this.host = host;
        foreach (var action in actions)
        {
            Items.Add(new ActionItemModel(action, host) { List = this });
        }

        Renumber();
        AddCommand = new RelayCommand(Add);
    }

    public ObservableCollection<ActionItemModel> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public RelayCommand AddCommand { get; }

    public bool HasErrors => Items.Any(item => item.Fields.Error is not null);

    public EquatableList<RuleAction> Build() => [.. Items.Select(item => item.Build())];

    public void Add()
    {
        Items.Add(new ActionItemModel(new RuleAction.Move(@"~\Documents", true, ConflictPolicy.Rename), host) { List = this });
        Restructured();
    }

    public void MoveUp(ActionItemModel item) => Move(item, -1);

    public void MoveDown(ActionItemModel item) => Move(item, 1);

    public void Delete(ActionItemModel item)
    {
        if (Items.Remove(item))
        {
            Restructured();
        }
    }

    private void Move(ActionItemModel item, int offset)
    {
        var index = Items.IndexOf(item);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= Items.Count)
        {
            return;
        }

        Items.Move(index, target);
        Restructured();
    }

    private void Restructured()
    {
        Renumber();
        OnChanged(nameof(IsEmpty));
        host.Changed();
    }

    private void Renumber()
    {
        for (var index = 0; index < Items.Count; index++)
        {
            Items[index].Number = (index + 1).ToString(CultureInfo.CurrentCulture) + ".";
        }
    }
}

/// <summary>One step: its type and the inputs for that type.</summary>
public sealed class ActionItemModel : ObservableObject
{
    private readonly IEditorHost host;
    private ActionType type;
    private FieldsModel fields;
    private Func<RuleAction> build;
    private string number = "1.";

    public ActionItemModel(RuleAction action, IEditorHost host)
    {
        ArgumentNullException.ThrowIfNull(action);
        this.host = host;
        type = TypeOf(action);
        (fields, build) = Load(action);
        MoveUpCommand = new RelayCommand(() => List?.MoveUp(this));
        MoveDownCommand = new RelayCommand(() => List?.MoveDown(this));
        DeleteCommand = new RelayCommand(() => List?.Delete(this));
    }

    public static IReadOnlyList<Choice<ActionType>> Types { get; } =
    [
        new(ActionType.Move, "Move to folder"),
        new(ActionType.Copy, "Copy to folder"),
        new(ActionType.Rename, "Rename"),
        new(ActionType.AddTags, "Add tags"),
        new(ActionType.RemoveTags, "Remove tags"),
        new(ActionType.SetColor, "Set color label"),
        new(ActionType.Trash, "Move to Recycle Bin"),
        new(ActionType.Open, "Open"),
        new(ActionType.Archive, "Compress to zip"),
        new(ActionType.Extract, "Extract archive"),
        new(ActionType.Alias, "Shortcut (.lnk)"),
        new(ActionType.Shortcut, "Run a Shortcut (Mac only)"),
        new(ActionType.Shell, "Run a PowerShell script"),
    ];

    internal ActionListModel? List { get; init; }

    public RelayCommand MoveUpCommand { get; }

    public RelayCommand MoveDownCommand { get; }

    public RelayCommand DeleteCommand { get; }

    public string Number
    {
        get => number;
        set => Set(ref number, value);
    }

    /// <summary>Picking another type starts from that type's usual settings, as on the Mac.</summary>
    public ActionType Type
    {
        get => type;
        set
        {
            if (!Set(ref type, value))
            {
                return;
            }

            (fields, build) = Load(DefaultAction(value));
            OnChanged(nameof(Fields));
            host.Changed();
        }
    }

    public FieldsModel Fields => fields;

    public RuleAction Build() => build();

    private static ActionType TypeOf(RuleAction action) => action switch
    {
        RuleAction.Move => ActionType.Move,
        RuleAction.Copy => ActionType.Copy,
        RuleAction.Rename => ActionType.Rename,
        RuleAction.AddTags => ActionType.AddTags,
        RuleAction.RemoveTags => ActionType.RemoveTags,
        RuleAction.SetColor => ActionType.SetColor,
        RuleAction.Trash => ActionType.Trash,
        RuleAction.Open => ActionType.Open,
        RuleAction.Archive => ActionType.Archive,
        RuleAction.Extract => ActionType.Extract,
        RuleAction.MakeAlias => ActionType.Alias,
        RuleAction.RunShortcut => ActionType.Shortcut,
        RuleAction.Shell => ActionType.Shell,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action.Verb, "Unknown action"),
    };

    private static RuleAction DefaultAction(ActionType type) => type switch
    {
        ActionType.Move => new RuleAction.Move(@"~\Documents", true, ConflictPolicy.Rename),
        ActionType.Copy => new RuleAction.Copy(@"~\Documents", true, ConflictPolicy.Rename),
        ActionType.Rename => new RuleAction.Rename("{date:yyyy-MM-dd} {name}.{ext}", ConflictPolicy.Rename),
        ActionType.AddTags => new RuleAction.AddTags(["Sorted"]),
        ActionType.RemoveTags => new RuleAction.RemoveTags(["Sorted"]),
        ActionType.SetColor => new RuleAction.SetColor(ColorLabel.Blue),
        ActionType.Trash => new RuleAction.Trash(),
        ActionType.Open => new RuleAction.Open(),
        ActionType.Archive => new RuleAction.Archive("", ConflictPolicy.Rename),
        ActionType.Extract => new RuleAction.Extract("", ConflictPolicy.Rename),
        ActionType.Alias => new RuleAction.MakeAlias(@"~\Desktop"),
        ActionType.Shortcut => new RuleAction.RunShortcut(""),
        _ => new RuleAction.Shell("Write-Output $env:TIDYUP_FILE"),
    };

    private (FieldsModel Fields, Func<RuleAction> Build) Load(RuleAction action)
    {
        switch (action)
        {
            case RuleAction.Move move:
            {
                var model = Destination(move.Destination, move.CreateFolders, move.OnConflict);
                return (model, () => new RuleAction.Move(model.StoredDestination, model.CreateFolders, model.Policy));
            }

            case RuleAction.Copy copy:
            {
                var model = Destination(copy.Destination, copy.CreateFolders, copy.OnConflict);
                return (model, () => new RuleAction.Copy(model.StoredDestination, model.CreateFolders, model.Policy));
            }

            case RuleAction.Rename rename:
            {
                var model = new RenameFieldsModel(rename.Pattern, rename.OnConflict, host);
                return (model, () => new RuleAction.Rename(model.Pattern, model.Policy));
            }

            case RuleAction.AddTags add:
            {
                var model = new ListFieldsModel(add.Tags, "Tags, separated by commas", "Tags", host);
                return (model, () => new RuleAction.AddTags(model.Items));
            }

            case RuleAction.RemoveTags remove:
            {
                var model = new ListFieldsModel(remove.Tags, "Tags, separated by commas", "Tags", host);
                return (model, () => new RuleAction.RemoveTags(model.Items));
            }

            case RuleAction.SetColor color:
            {
                var model = new ColorFieldsModel(color.Color, host);
                return (model, () => new RuleAction.SetColor(model.Label));
            }

            case RuleAction.Trash:
                return (new NoteFieldsModel("Goes to the Recycle Bin (never deleted for good). Can be undone.", host),
                    () => new RuleAction.Trash());

            case RuleAction.Open:
                return (new NoteFieldsModel("Opens the item with its default app.", host), () => new RuleAction.Open());

            case RuleAction.Archive archive:
            {
                var model = new DestinationFieldsModel(archive.Destination, null, archive.OnConflict,
                    "Folder for the zip (empty = next to the file)", "Zip destination folder",
                    "Makes name.ext.zip; the original stays. Add “Move to Recycle Bin” after it to replace the original.",
                    showsTokenHint: false, host);
                return (model, () => new RuleAction.Archive(model.StoredDestination, model.Policy));
            }

            case RuleAction.Extract extract:
            {
                var model = new DestinationFieldsModel(extract.Destination, null, extract.OnConflict,
                    "Folder to unpack into (empty = next to the archive)", "Folder to unpack into",
                    "Unpacks .zip and .tar(.gz) into a folder named after the archive; the archive stays. .7z and .rar are skipped.",
                    showsTokenHint: false, host);
                return (model, () => new RuleAction.Extract(model.StoredDestination, model.Policy));
            }

            case RuleAction.MakeAlias alias:
            {
                var model = new DestinationFieldsModel(alias.Destination, null, null,
                    "Folder for the shortcut", "Folder for the shortcut",
                    "A shortcut (.lnk) opens the file from this folder. Undo sends the shortcut to the Recycle Bin.",
                    showsTokenHint: false, host);
                return (model, () => new RuleAction.MakeAlias(model.StoredDestination));
            }

            case RuleAction.RunShortcut shortcut:
            {
                var model = new ShortcutFieldsModel(shortcut.ShortcutName, host);
                return (model, () => new RuleAction.RunShortcut(model.Name));
            }

            case RuleAction.Shell shell:
            {
                var model = new ShellFieldsModel(shell.Script, host);
                return (model, () => new RuleAction.Shell(model.Script));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action.Verb, "Unknown action");
        }
    }

    private DestinationFieldsModel Destination(string destination, bool createFolders, ConflictPolicy policy) =>
        new(destination, createFolders, policy, @"Folder, e.g. C:\Users\you\Pictures\{added.year}", "Destination folder", null,
            showsTokenHint: true, host);
}
