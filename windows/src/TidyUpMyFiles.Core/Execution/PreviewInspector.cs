using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Execution;

/// <summary>What will happen when a step's destination name is already taken.</summary>
public abstract record PreviewConflict
{
    public sealed record None : PreviewConflict;

    /// <summary>Taken (on disk or by another waiting item): it will get this numbered name instead.</summary>
    public sealed record Numbered(string Name) : PreviewConflict;

    /// <summary>Taken and the rule says skip: the item stays where it is.</summary>
    public sealed record Skipped : PreviewConflict;

    /// <summary>Taken and the rule allows replacing: the existing item goes to the Recycle Bin first.</summary>
    public sealed record Replaces : PreviewConflict;

    /// <summary>Taken, the rule asks to replace but hasn't allowed it: the item stays where it is.</summary>
    public sealed record Blocked : PreviewConflict;

    /// <summary>Taken: the item already there is renamed to this, and the item takes the name.</summary>
    public sealed record MovesExistingAside(string Name) : PreviewConflict;

    public bool StopsItem => this is Skipped or Blocked;
}

/// <summary>One action of a waiting item, with its predicted outcome.</summary>
/// <param name="PlannedTo">Where the rule asks for (before the name check).</param>
/// <param name="FinalTo">Where it will really end up; null when it is skipped or goes to the Recycle Bin.</param>
public sealed record StepPreview(
    int Index, RuleAction Action, string From, string? PlannedTo, string? FinalTo, PreviewConflict Conflict, bool CreatesFolder)
{
    public string Verb => Action.Verb;

    public bool MovesItem => Verb is "move" or "rename";
}

/// <summary>Everything the Preview screen shows about one waiting item.</summary>
public sealed record PreviewDetail(
    PreviewItem Item, long? Size, FileKind Kind, DateTimeOffset? Added, DateTimeOffset? Modified, EquatableList<StepPreview> Steps)
{
    private static readonly string[] MainVerbs = ["move", "copy", "archive", "extract", "alias", "trash"];

    public string Id => Item.Id;

    /// <summary>The step that decides where the item goes (move, copy, rename, zip or Recycle Bin).</summary>
    public StepPreview? MainStep =>
        Steps.FirstOrDefault(step => MainVerbs.Contains(step.Verb)) ?? Steps.FirstOrDefault(step => step.Verb == "rename")
        ?? (Steps.Count > 0 ? Steps[0] : null);

    public bool GoesToTrash => Steps.Any(step => step.Verb == "trash");

    /// <summary>Where the item itself will be afterwards; null when it goes to the Recycle Bin or a step is skipped.</summary>
    public string? FinalLocation =>
        GoesToTrash || IsBlocked ? null : Steps.LastOrDefault(step => step.MovesItem)?.FinalTo ?? Item.File;

    public bool NameChanges =>
        FinalLocation is { } final && !string.Equals(Path.GetFileName(final), Path.GetFileName(Item.File), StringComparison.Ordinal);

    public bool HasConflict => Steps.Any(step => step.Conflict is not PreviewConflict.None);

    public bool CreatesFolder => Steps.Any(step => step.CreatesFolder);

    public bool IsBlocked => Steps.Any(step => step.Conflict.StopsItem);

    /// <summary>The folder the main step sends the item to, for grouping.</summary>
    public string? DestinationFolder =>
        MainStep is { } step && step.Verb != "trash" && (step.FinalTo ?? step.PlannedTo) is { } to ? Path.GetDirectoryName(to) : null;
}

/// <summary>
/// Predicts the outcome of waiting items in order, as running them all would: earlier items claim names that later
/// items then can't use. Reads the disk but changes nothing.
/// </summary>
public static class PreviewInspector
{
    private const int MaxCounter = 10_000;

    public static IReadOnlyList<PreviewDetail> Inspect(IReadOnlyList<PreviewItem> items)
    {
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var claimedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. items.Select(item => Inspect(item, claimed, claimedFolders))];
    }

    private static string Key(string path) => PathTools.Canonical(path);

    private static PreviewDetail Inspect(PreviewItem item, HashSet<string> claimed, HashSet<string> claimedFolders)
    {
        var current = item.File;
        List<StepPreview> steps = [];
        var stopped = false;
        for (var index = 0; index < item.Steps.Count && !stopped; index++)
        {
            var action = item.Steps[index].Action;
            var preview = new StepPreview(index, action, current, null, null, new PreviewConflict.None(), false);
            switch (action)
            {
                case RuleAction.Move or RuleAction.Copy or RuleAction.Rename or RuleAction.Archive or RuleAction.Extract or RuleAction.MakeAlias:
                    if (item.Steps[index].Target is not { } target)
                    {
                        break;
                    }

                    var folder = Path.GetDirectoryName(target)!;
                    var name = action switch
                    {
                        RuleAction.Rename => Path.GetFileName(target),
                        RuleAction.Archive => Path.GetFileName(current) + ".zip",
                        RuleAction.Extract => RuleEngine.ArchiveBaseName(Path.GetFileName(current)),
                        RuleAction.MakeAlias => Path.GetFileName(current) + " alias.lnk",
                        _ => Path.GetFileName(current),
                    };
                    var planned = Path.Combine(folder, name);
                    var taken = (Exists(planned) && !string.Equals(Key(planned), Key(current), StringComparison.OrdinalIgnoreCase))
                        || claimed.Contains(Key(planned));
                    string? final = planned;
                    PreviewConflict conflict = new PreviewConflict.None();
                    if (taken)
                    {
                        switch (action.Conflict ?? ConflictPolicy.Rename)
                        {
                            case ConflictPolicy.Rename:
                                final = FreeName(planned, claimed);
                                conflict = new PreviewConflict.Numbered(final is null ? name : Path.GetFileName(final));
                                break;
                            case ConflictPolicy.Skip:
                                final = null;
                                conflict = new PreviewConflict.Skipped();
                                break;
                            case ConflictPolicy.Overwrite when item.AllowOverwrite:
                                conflict = new PreviewConflict.Replaces();
                                break;
                            case ConflictPolicy.Overwrite:
                                final = null;
                                conflict = new PreviewConflict.Blocked();
                                break;
                            case ConflictPolicy.RenameExisting:
                                if (FreeName(planned, claimed) is { } aside)
                                {
                                    claimed.Add(Key(aside));
                                    conflict = new PreviewConflict.MovesExistingAside(Path.GetFileName(aside));
                                }

                                break;
                        }
                    }

                    preview = preview with
                    {
                        PlannedTo = planned,
                        FinalTo = final,
                        Conflict = conflict,
                        CreatesFolder = !Directory.Exists(folder) && !claimedFolders.Contains(Key(folder)),
                    };
                    if (final is not null)
                    {
                        claimed.Add(Key(final));
                        claimedFolders.Add(Key(folder));
                        if (preview.MovesItem)
                        {
                            current = final;
                        }
                    }
                    else
                    {
                        stopped = true;
                    }

                    break;
                case RuleAction.Trash:
                    stopped = true;
                    break;
            }

            steps.Add(preview);
        }

        FileSystemInfo info = Directory.Exists(item.File) ? new DirectoryInfo(item.File) : new FileInfo(item.File);
        var exists = info.Exists;
        return new PreviewDetail(
            item,
            exists && info is FileInfo file ? file.Length : null,
            FileKinds.Classify(Path.GetFileName(item.File), info is DirectoryInfo),
            exists ? new DateTimeOffset(info.CreationTimeUtc) : null,
            exists ? new DateTimeOffset(info.LastWriteTimeUtc) : null,
            [.. steps]);
    }

    private static string? FreeName(string path, HashSet<string> claimed)
    {
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        for (var counter = 2; counter <= MaxCounter; counter++)
        {
            var candidate = Path.Combine(folder, PathTools.Numbered(name, counter));
            if (!Exists(candidate) && !claimed.Contains(Key(candidate)))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
