using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Model;

public enum RuleMode
{
    /// <summary>Matches are only shown in the preview list until the person runs them.</summary>
    Preview,

    /// <summary>Matches are acted on automatically.</summary>
    Live,
}

public enum ConflictPolicy
{
    /// <summary>Leave the item where it is.</summary>
    Skip,

    /// <summary>The new item gets a number ("name 2.ext").</summary>
    Rename,

    /// <summary>The existing file goes to the Trash first, then the new item takes its name (needs <c>allow_overwrite</c>).</summary>
    Overwrite,

    /// <summary>The existing file gets a number ("name 2.ext") and the new item takes the name.</summary>
    RenameExisting,
}

public abstract record RuleAction
{
    /// <summary><c>Destination</c> is a folder template; relative paths are resolved against the file's folder.</summary>
    public sealed record Move(string Destination, bool CreateFolders, ConflictPolicy OnConflict) : RuleAction;

    public sealed record Copy(string Destination, bool CreateFolders, ConflictPolicy OnConflict) : RuleAction;

    public sealed record Rename(string Pattern, ConflictPolicy OnConflict) : RuleAction;

    public sealed record AddTags(EquatableList<string> Tags) : RuleAction;

    public sealed record RemoveTags(EquatableList<string> Tags) : RuleAction;

    public sealed record SetColor(ColorLabel Color) : RuleAction;

    public sealed record Trash : RuleAction;

    public sealed record Open : RuleAction;

    /// <summary>Runs only when shell scripts are allowed in General settings.</summary>
    public sealed record Shell(string Script) : RuleAction;

    /// <summary>Zips the item into <c>Destination</c> (a folder template; empty means beside the file). The original stays.</summary>
    public sealed record Archive(string Destination, ConflictPolicy OnConflict) : RuleAction;

    /// <summary>
    /// Unpacks a .zip or .tar(.gz/.bz2/.xz) into a folder named after it inside <c>Destination</c>
    /// (a folder template; empty means beside the archive). The archive stays.
    /// </summary>
    public sealed record Extract(string Destination, ConflictPolicy OnConflict) : RuleAction;

    /// <summary>Makes a link to the item in <c>Destination</c>.</summary>
    public sealed record MakeAlias(string Destination) : RuleAction;

    /// <summary>Runs a Shortcut from the Shortcuts app (macOS only; Windows keeps the step but never runs it).</summary>
    public sealed record RunShortcut(string ShortcutName) : RuleAction;

    /// <summary>The key used in rules.yaml.</summary>
    public string Verb => this switch
    {
        Move => "move",
        Copy => "copy",
        Rename => "rename",
        AddTags => "add_tags",
        RemoveTags => "remove_tags",
        SetColor => "set_color",
        Trash => "trash",
        Open => "open",
        Shell => "shell",
        Archive => "archive",
        Extract => "extract",
        MakeAlias => "alias",
        RunShortcut => "shortcut",
        _ => throw new InvalidOperationException($"Unknown action {GetType().Name}"),
    };

    public ConflictPolicy? Conflict => this switch
    {
        Move move => move.OnConflict,
        Copy copy => copy.OnConflict,
        Rename rename => rename.OnConflict,
        Archive archive => archive.OnConflict,
        Extract extract => extract.OnConflict,
        _ => null,
    };
}

/// <summary>
/// Equality ignores <see cref="Id"/>, the identity used by the editor; <see cref="IsSameRule"/> also ignores the template.
/// </summary>
public sealed record Rule(
    string Name,
    Condition Condition,
    EquatableList<RuleAction> Actions,
    bool Enabled = true,
    RuleMode Mode = RuleMode.Preview,
    bool ContinueMatching = false,
    bool AllowOverwrite = false,
    string? TemplateId = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public bool Equals(Rule? other) =>
        other is not null
        && Name == other.Name
        && Enabled == other.Enabled
        && Mode == other.Mode
        && ContinueMatching == other.ContinueMatching
        && AllowOverwrite == other.AllowOverwrite
        && TemplateId == other.TemplateId
        && Condition.Equals(other.Condition)
        && Actions.Equals(other.Actions);

    public override int GetHashCode() =>
        HashCode.Combine(Name, Enabled, Mode, ContinueMatching, AllowOverwrite, TemplateId, Condition, Actions);

    /// <summary>Same behaviour, ignoring the identity used by the editor.</summary>
    public bool IsSameRule(Rule other) => (other with { TemplateId = TemplateId }).Equals(this);
}

public sealed record WatchedFolder(
    string Path,
    bool Enabled = true,
    bool IncludeSubfolders = false,
    EquatableList<string>? Exclude = null,
    EquatableList<Rule>? Rules = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Name patterns (<c>*.part</c>, <c>Keep*</c>) that this folder's rules never touch.</summary>
    public EquatableList<string> Exclude { get; init; } = Exclude ?? EquatableList.Empty<string>();

    public EquatableList<Rule> Rules { get; init; } = Rules ?? EquatableList.Empty<Rule>();

    public bool Equals(WatchedFolder? other) =>
        other is not null
        && Path == other.Path
        && Enabled == other.Enabled
        && IncludeSubfolders == other.IncludeSubfolders
        && Exclude.Equals(other.Exclude)
        && Rules.Equals(other.Rules);

    /// <summary>The folder's real location: <see cref="Path"/> as stored, with <c>~</c> expanded. Use this for anything on disk.</summary>
    public string FullPath => PathTools.ExpandTilde(Path);

    /// <summary><see cref="Path"/> as shown to the person: with <c>\</c> on Windows, whatever rules.yaml says.</summary>
    public string DisplayPath => PathTools.ForDisplay(Path);

    public override int GetHashCode() => HashCode.Combine(Path, Enabled, IncludeSubfolders, Exclude, Rules);

    /// <summary>Rules that are on but only preview; turned-off rules are not counted.</summary>
    public int PreviewRuleCount => Rules.Count(rule => rule.Enabled && rule.Mode == RuleMode.Preview);

    /// <summary>The folder with every rule counted by <see cref="PreviewRuleCount"/> turned live.</summary>
    public WatchedFolder WithPreviewRulesLive() => this with
    {
        Rules = [.. Rules.Select(rule => rule.Enabled && rule.Mode == RuleMode.Preview ? rule with { Mode = RuleMode.Live } : rule)],
    };

    /// <summary>Matches the file name against <see cref="Exclude"/>, ignoring case. Accepts <c>/</c> and <c>\</c> separators.</summary>
    public bool IsExcluded(string path)
    {
        var name = path[(path.AsSpan().LastIndexOfAny('/', '\\') + 1)..];
        return Exclude.Any(pattern => pattern.Length > 0 && Glob.IsMatch(pattern, name));
    }
}

public sealed record RulesConfig(int Version = 1, EquatableList<WatchedFolder>? Folders = null)
{
    public EquatableList<WatchedFolder> Folders { get; init; } = Folders ?? EquatableList.Empty<WatchedFolder>();

    /// <summary>
    /// Folders listed more than once, however each is written (<c>~\Downloads</c>, <c>C:/Users/me/Downloads</c>),
    /// each shown as first written. They are kept as they are, so the person decides which entry to remove.
    /// </summary>
    public IReadOnlyList<string> RepeatedFolders()
    {
        var firstWritten = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<string> repeated = [];
        foreach (var folder in Folders)
        {
            string canonical;
            try
            {
                canonical = PathTools.Canonical(folder.FullPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                continue;
            }

            if (!firstWritten.TryAdd(canonical, folder.DisplayPath) && !repeated.Contains(firstWritten[canonical]))
            {
                repeated.Add(firstWritten[canonical]);
            }
        }

        return repeated;
    }

    /// <summary>Drops rules that repeat an earlier one in the same folder exactly (or share its template). Also returns how many.</summary>
    public (RulesConfig Config, int Removed) RemoveDuplicateRules()
    {
        var removed = 0;
        var folders = Folders.Select(folder =>
        {
            List<Rule> kept = [];
            foreach (var rule in folder.Rules)
            {
                var duplicate = kept.Any(existing =>
                    existing.IsSameRule(rule) || (rule.TemplateId is not null && existing.TemplateId == rule.TemplateId));
                if (duplicate)
                {
                    removed++;
                }
                else
                {
                    kept.Add(rule);
                }
            }

            return folder with { Rules = kept.ToArray() };
        }).ToArray();
        return (this with { Folders = folders }, removed);
    }
}
