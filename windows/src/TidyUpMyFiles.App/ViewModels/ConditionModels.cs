using System.Collections.ObjectModel;
using System.Collections.Specialized;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.ViewModels;

public enum LeafType
{
    Name, Extension, Kind, Size, Created, Modified, Added, Age, Tag, Color, Source, Folder, Contents, Duplicate, Taken,
    LastOpened, Empty,
}

/// <summary>Something that holds condition editors and can swap one for another (wrap in a group, remove NOT, delete).</summary>
public interface IConditionParent
{
    void Replace(ConditionNodeModel old, ConditionNodeModel replacement);

    void Remove(ConditionNodeModel node);
}

/// <summary>"When": the top of the condition tree.</summary>
public sealed class ConditionRootModel : ObservableObject, IConditionParent
{
    private readonly IEditorHost host;
    private ConditionNodeModel node;

    public ConditionRootModel(Condition condition, IEditorHost host)
    {
        this.host = host;
        node = ConditionNodeModel.Create(condition, this, host);
    }

    public ConditionNodeModel Node
    {
        get => node;
        private set => Set(ref node, value);
    }

    public bool HasErrors => node.HasErrors;

    public Condition Build() => node.Build();

    public void Replace(ConditionNodeModel old, ConditionNodeModel replacement)
    {
        if (ReferenceEquals(old, node))
        {
            replacement.Parent = this;
            Node = replacement;
            host.Changed();
        }
    }

    public void Remove(ConditionNodeModel node)
    {
        // The top condition can't be deleted, only changed.
    }
}

/// <summary>One editor in the condition tree: an AND/OR group, a NOT, or a single test.</summary>
public abstract class ConditionNodeModel : ObservableObject
{
    private IConditionParent parent;

    private protected ConditionNodeModel(IConditionParent parent, IEditorHost host)
    {
        this.parent = parent;
        Host = host;
        DeleteCommand = new RelayCommand(() => Parent.Remove(this));
        WrapInNotCommand = new RelayCommand(WrapInNot);
    }

    public IConditionParent Parent
    {
        get => parent;
        internal set
        {
            if (Set(ref parent, value))
            {
                OnChanged(nameof(CanDelete));
            }
        }
    }

    protected IEditorHost Host { get; }

    /// <summary>Only tests inside a group have a delete button (the top one and the inside of a NOT don't).</summary>
    public bool CanDelete => Parent is GroupConditionModel;

    public RelayCommand DeleteCommand { get; }

    public RelayCommand WrapInNotCommand { get; }

    public abstract bool HasErrors { get; }

    public abstract Condition Build();

    public void WrapInNot() => Parent.Replace(this, Create(new Condition.Not(Build()), Parent, Host));

    internal static ConditionNodeModel Create(Condition condition, IConditionParent parent, IEditorHost host) => condition switch
    {
        Condition.All or Condition.Any => new GroupConditionModel(condition, parent, host),
        Condition.Not not => new NotConditionModel(not, parent, host),
        _ => new LeafConditionModel(condition, parent, host),
    };
}

/// <summary>"All of these (AND)" or "Any of these (OR)", with any number of conditions inside.</summary>
public sealed class GroupConditionModel : ConditionNodeModel, IConditionParent
{
    private bool isAll;

    public GroupConditionModel(Condition condition, IConditionParent parent, IEditorHost host)
        : base(parent, host)
    {
        IReadOnlyList<Condition> items = condition switch
        {
            Condition.All all => all.Items,
            Condition.Any any => any.Items,
            _ => [],
        };
        isAll = condition is not Condition.Any;
        foreach (var item in items)
        {
            Children.Add(Create(item, this, host));
        }

        Children.CollectionChanged += OnChildrenChanged;
        AddMenu = new MenuSource(() =>
        [
            new MenuEntry("Condition", AddCondition),
            new MenuEntry("AND group", AddAndGroup),
            new MenuEntry("OR group", AddOrGroup),
            new MenuEntry("NOT", AddNot),
            MenuEntry.Separator,
            new MenuEntry("Wrap this group in NOT", WrapInNot),
        ]);
    }

    public static IReadOnlyList<Choice<bool>> GroupTypes { get; } = [new(true, "All of these (AND)"), new(false, "Any of these (OR)")];

    public ObservableCollection<ConditionNodeModel> Children { get; } = [];

    public MenuSource AddMenu { get; }

    public bool IsAll
    {
        get => isAll;
        set
        {
            if (Set(ref isAll, value))
            {
                OnChanged(nameof(EmptyText));
                Host.Changed();
            }
        }
    }

    public bool IsEmpty => Children.Count == 0;

    public string EmptyText => isAll ? "Empty AND group: matches every item." : "Empty OR group: matches nothing.";

    public override bool HasErrors => Children.Any(child => child.HasErrors);

    public override Condition Build()
    {
        EquatableList<Condition> items = [.. Children.Select(child => child.Build())];
        return isAll ? new Condition.All(items) : new Condition.Any(items);
    }

    public void AddCondition() => Children.Add(Create(new Condition.Name(new TextMatch { Contains = "" }), this, Host));

    public void AddAndGroup() => Children.Add(Create(new Condition.All([new Condition.Kind(FileKind.Image)]), this, Host));

    public void AddOrGroup() => Children.Add(Create(new Condition.Any([new Condition.Kind(FileKind.Image)]), this, Host));

    public void AddNot() => Children.Add(Create(new Condition.Not(new Condition.Name(new TextMatch { Contains = "" })), this, Host));

    public void Replace(ConditionNodeModel old, ConditionNodeModel replacement)
    {
        var index = Children.IndexOf(old);
        if (index >= 0)
        {
            replacement.Parent = this;
            Children[index] = replacement;
        }
    }

    public void Remove(ConditionNodeModel node) => Children.Remove(node);

    private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnChanged(nameof(IsEmpty));
        Host.Changed();
    }
}

/// <summary>NOT: none of what is inside may be true.</summary>
public sealed class NotConditionModel : ConditionNodeModel, IConditionParent
{
    private ConditionNodeModel inner;

    public NotConditionModel(Condition.Not condition, IConditionParent parent, IEditorHost host)
        : base(parent, host)
    {
        ArgumentNullException.ThrowIfNull(condition);
        inner = Create(condition.Inner, this, host);
        RemoveNotCommand = new RelayCommand(RemoveNot);
    }

    public ConditionNodeModel Inner
    {
        get => inner;
        private set => Set(ref inner, value);
    }

    public RelayCommand RemoveNotCommand { get; }

    public override bool HasErrors => inner.HasErrors;

    public override Condition Build() => new Condition.Not(inner.Build());

    public void RemoveNot() => Parent.Replace(this, inner);

    public void Replace(ConditionNodeModel old, ConditionNodeModel replacement)
    {
        if (ReferenceEquals(old, inner))
        {
            replacement.Parent = this;
            Inner = replacement;
            Host.Changed();
        }
    }

    public void Remove(ConditionNodeModel node)
    {
        // The inside of a NOT is changed or unwrapped, not deleted.
    }
}

/// <summary>A single test, such as "Name contains invoice".</summary>
public sealed class LeafConditionModel : ConditionNodeModel
{
    private static readonly IReadOnlyList<Choice<bool>> DuplicateChoices =
        [new(true, "yes — same content as an earlier item"), new(false, "no")];

    private readonly IEditorHost fieldHost;
    private LeafType type;
    private FieldsModel fields;
    private Func<Condition> build;

    /// <summary>The test as loaded; it is written back unchanged until the person edits this test.</summary>
    private Condition? untouched;

    public LeafConditionModel(Condition condition, IConditionParent parent, IEditorHost host)
        : base(parent, host)
    {
        ArgumentNullException.ThrowIfNull(condition);
        fieldHost = new TouchHost(this, host);
        type = TypeOf(condition);
        untouched = condition;
        (fields, build) = CanEdit(condition)
            ? Load(condition)
            : (new NoteFieldsModel(ReadOnlyNote, host), () => condition);
        MoreMenu = new MenuSource(() =>
        [
            new MenuEntry("Wrap in AND group", () => Wrap(all: true)),
            new MenuEntry("Wrap in OR group", () => Wrap(all: false)),
            new MenuEntry("Wrap in NOT", WrapInNot),
        ]);
    }

    public static IReadOnlyList<Choice<LeafType>> Types { get; } =
    [
        new(LeafType.Name, "Name"),
        new(LeafType.Extension, "Extension"),
        new(LeafType.Kind, "Kind"),
        new(LeafType.Size, "Size"),
        new(LeafType.Created, "Date created"),
        new(LeafType.Modified, "Date modified"),
        new(LeafType.Added, "Date added"),
        new(LeafType.Age, "Age (days)"),
        new(LeafType.Tag, "Tag"),
        new(LeafType.Color, "Color label"),
        new(LeafType.Source, "Downloaded from"),
        new(LeafType.Folder, "Is a folder"),
        new(LeafType.Contents, "Contents (text inside)"),
        new(LeafType.Duplicate, "Is a duplicate"),
        new(LeafType.Taken, "Photo taken"),
        new(LeafType.LastOpened, "Last opened"),
        new(LeafType.Empty, "Is empty"),
    ];

    public MenuSource MoreMenu { get; }

    /// <summary>Picking another type starts from that type's usual test, as on the Mac.</summary>
    public LeafType Type
    {
        get => type;
        set
        {
            if (!Set(ref type, value))
            {
                return;
            }

            untouched = null;
            (fields, build) = Load(DefaultCondition(value));
            OnChanged(nameof(Fields));
            Host.Changed();
        }
    }

    public FieldsModel Fields => fields;

    public override bool HasErrors => fields.Error is not null;

    public override Condition Build() => untouched ?? build();

    public const string ReadOnlyNote =
        "This test uses settings the editor can't show (such as a range or two text matches). It is kept as it is; change it in rules.yaml, or pick another type here to start again.";

    /// <summary>
    /// Whether the inputs can show this test exactly. Others (ranges, gte/lte/eq, two text matches, has and lacks,
    /// a day that isn't a date) are shown read-only, so nothing is rewritten behind the person's back.
    /// </summary>
    private static bool CanEdit(Condition condition) => condition switch
    {
        Condition.Name { Match: var match } => OneText(match),
        Condition.SourceUrl { Match: var match } => OneText(match),
        Condition.Contents { Match: var match } => OneText(match),
        Condition.Size { Match: var match } => OneBound(match),
        Condition.AgeDays { Match: var match } => OneBound(match),
        Condition.Created { Match: var match } => OneDate(match),
        Condition.Modified { Match: var match } => OneDate(match),
        Condition.Added { Match: var match } => OneDate(match),
        Condition.Taken { Match: var match } => OneDate(match),
        Condition.LastOpened { Match: var match } => OneDate(match),
        Condition.Tag { Match: var match } => (match.Has is null) != (match.Lacks is null),
        Condition.FileExtension extension => extension.Extensions.All(item =>
            item.Length > 0 && item.Trim() == item && !item.Contains(',', StringComparison.Ordinal)),
        _ => true,
    };

    private static bool OneText(TextMatch match) =>
        new[] { match.Contains, match.StartsWith, match.EndsWith, match.EqualsText, match.Regex, match.Glob }.Count(text => text is not null) == 1;

    private static bool OneBound(NumberMatch match) =>
        match is { AtLeast: null, AtMost: null, EqualTo: null } && (match.GreaterThan is null) != (match.LessThan is null);

    private static bool OneDate(DateMatch match)
    {
        var set = new object?[] { match.Before, match.After, match.OlderThanDays, match.NewerThanDays }.Count(value => value is not null);
        var day = match.Before ?? match.After;
        return set == 1 && (day is null || DateTime.TryParseExact(day, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _));
    }

    /// <summary>Passes edits on to the editor, and from then on this test is built from its inputs.</summary>
    private sealed class TouchHost(LeafConditionModel leaf, IEditorHost host) : IEditorHost
    {
        public bool ShellAllowed => host.ShellAllowed;

        public void Changed()
        {
            leaf.untouched = null;
            host.Changed();
        }

        public string? PickFolder(string startingAt) => host.PickFolder(startingAt);

        public string? FolderRefusal(string path) => host.FolderRefusal(path);
    }

    private void Wrap(bool all)
    {
        EquatableList<Condition> items = [Build()];
        Parent.Replace(this, Create(all ? new Condition.All(items) : new Condition.Any(items), Parent, Host));
    }

    private static LeafType TypeOf(Condition condition) => condition switch
    {
        Condition.Name => LeafType.Name,
        Condition.FileExtension => LeafType.Extension,
        Condition.Kind => LeafType.Kind,
        Condition.Size => LeafType.Size,
        Condition.Created => LeafType.Created,
        Condition.Modified => LeafType.Modified,
        Condition.Added => LeafType.Added,
        Condition.AgeDays => LeafType.Age,
        Condition.Tag => LeafType.Tag,
        Condition.Color => LeafType.Color,
        Condition.SourceUrl => LeafType.Source,
        Condition.Contents => LeafType.Contents,
        Condition.Duplicate => LeafType.Duplicate,
        Condition.Taken => LeafType.Taken,
        Condition.LastOpened => LeafType.LastOpened,
        Condition.IsEmpty => LeafType.Empty,
        _ => LeafType.Folder,
    };

    private static Condition DefaultCondition(LeafType type) => type switch
    {
        LeafType.Name => new Condition.Name(new TextMatch { Contains = "" }),
        LeafType.Extension => new Condition.FileExtension(["pdf"]),
        LeafType.Kind => new Condition.Kind(FileKind.Image),
        LeafType.Size => new Condition.Size(new NumberMatch { GreaterThan = 10_000_000 }),
        LeafType.Created => new Condition.Created(new DateMatch { OlderThanDays = 7 }),
        LeafType.Modified => new Condition.Modified(new DateMatch { OlderThanDays = 7 }),
        LeafType.Added => new Condition.Added(new DateMatch { OlderThanDays = 7 }),
        LeafType.Age => new Condition.AgeDays(new NumberMatch { GreaterThan = 30 }),
        LeafType.Tag => new Condition.Tag(new TagMatch { Has = "Red" }),
        LeafType.Color => new Condition.Color(ColorLabel.Red),
        LeafType.Source => new Condition.SourceUrl(new TextMatch { Contains = "" }),
        LeafType.Contents => new Condition.Contents(new TextMatch { Contains = "" }),
        LeafType.Duplicate => new Condition.Duplicate(true),
        LeafType.Taken => new Condition.Taken(new DateMatch { OlderThanDays = 365 }),
        LeafType.LastOpened => new Condition.LastOpened(new DateMatch { OlderThanDays = 90 }),
        LeafType.Empty => new Condition.IsEmpty(true),
        _ => new Condition.IsFolder(true),
    };

    private (FieldsModel Fields, Func<Condition> Build) Load(Condition condition)
    {
        switch (condition)
        {
            case Condition.Name name:
                return Text(name.Match, match => new Condition.Name(match));
            case Condition.SourceUrl source:
                return Text(source.Match, match => new Condition.SourceUrl(match));
            case Condition.Contents contents:
                return Text(contents.Match, match => new Condition.Contents(match));
            case Condition.FileExtension extension:
            {
                var model = new ListFieldsModel(extension.Extensions, "pdf, docx", "Extensions, separated by commas", fieldHost);
                return (model, () => new Condition.FileExtension(model.Items));
            }

            case Condition.Kind kind:
            {
                var model = new KindFieldsModel(kind.Value, fieldHost);
                return (model, () => new Condition.Kind(model.Kind));
            }

            case Condition.Size size:
            {
                var model = new SizeFieldsModel(size.Match, fieldHost);
                return (model, () => new Condition.Size(model.Match));
            }

            case Condition.AgeDays age:
            {
                var model = new NumberFieldsModel(age.Match, "days", fieldHost);
                return (model, () => new Condition.AgeDays(model.Match));
            }

            case Condition.Created created:
                return Date(created.Match, match => new Condition.Created(match));
            case Condition.Modified modified:
                return Date(modified.Match, match => new Condition.Modified(match));
            case Condition.Added added:
                return Date(added.Match, match => new Condition.Added(match));
            case Condition.Taken taken:
                return Date(taken.Match, match => new Condition.Taken(match));
            case Condition.LastOpened lastOpened:
                return Date(lastOpened.Match, match => new Condition.LastOpened(match));
            case Condition.Tag tag:
            {
                var model = new TagFieldsModel(tag.Match, fieldHost);
                return (model, () => new Condition.Tag(model.Match));
            }

            case Condition.Color color:
            {
                var model = new ColorFieldsModel(color.Value, fieldHost);
                return (model, () => new Condition.Color(model.Label));
            }

            case Condition.Duplicate duplicate:
            {
                var model = new FlagFieldsModel(duplicate.Value, DuplicateChoices, fieldHost);
                return (model, () => new Condition.Duplicate(model.Value));
            }

            case Condition.IsEmpty empty:
            {
                var model = new FlagFieldsModel(empty.Value, FieldsModel.YesNo, fieldHost);
                return (model, () => new Condition.IsEmpty(model.Value));
            }

            case Condition.IsFolder folder:
            {
                var model = new FlagFieldsModel(folder.Value, FieldsModel.YesNo, fieldHost);
                return (model, () => new Condition.IsFolder(model.Value));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(condition), condition.GetType().Name, "Not a single test");
        }
    }

    private (FieldsModel, Func<Condition>) Text(TextMatch match, Func<TextMatch, Condition> make)
    {
        var model = new TextFieldsModel(match, fieldHost);
        return (model, () => make(model.Match));
    }

    private (FieldsModel, Func<Condition>) Date(DateMatch match, Func<DateMatch, Condition> make)
    {
        var model = new DateFieldsModel(match, fieldHost);
        return (model, () => make(model.Match));
    }
}
