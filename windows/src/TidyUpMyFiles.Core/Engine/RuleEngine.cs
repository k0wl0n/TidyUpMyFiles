using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Engine;

/// <summary>One action of a rule, resolved for a specific file but not yet run.</summary>
/// <param name="Action">What to do.</param>
/// <param name="Source">Where the file is when this step starts.</param>
/// <param name="Target">Proposed new location for move, copy and rename (before name conflicts are resolved).</param>
public sealed record PlannedStep(RuleAction Action, string Source, string? Target)
{
    public string Summary
    {
        get
        {
            var targetText = Target is null ? "" : PathTools.ForDisplay(Target);
            return Action switch
            {
                RuleAction.Move => $"Move to {targetText}",
                RuleAction.Copy => $"Copy to {targetText}",
                RuleAction.Rename => $"Rename to {(Target is null ? "" : Path.GetFileName(Target))}",
                RuleAction.AddTags add => $"Add tags {string.Join(", ", add.Tags)}",
                RuleAction.RemoveTags remove => $"Remove tags {string.Join(", ", remove.Tags)}",
                RuleAction.SetColor color => $"Set color label {color.Color}",
                RuleAction.Trash => "Move to the Recycle Bin",
                RuleAction.Open => "Open",
                RuleAction.Shell => "Run shell script",
                RuleAction.Archive => $"Zip to {targetText}",
                RuleAction.Extract => $"Extract to {targetText}",
                RuleAction.MakeAlias => $"Make a shortcut in {(Target is null ? "" : PathTools.ForDisplay(Path.GetDirectoryName(Target) ?? ""))}",
                RuleAction.RunShortcut shortcut => $"Run Shortcut “{shortcut.ShortcutName}”",
                _ => Action.Verb,
            };
        }
    }
}

public sealed record RuleMatch(Rule Rule, IReadOnlyList<PlannedStep> Steps);

/// <summary>Pure decision logic: which rules match a file and what they would do. No file system access.</summary>
public sealed class RuleEngine(DateTimeOffset now, TimeZoneInfo timeZone)
{
    /// <summary>Archive extensions <c>extract</c> understands, longest first.</summary>
    private static readonly string[] ExtractableExtensions = [".tar.gz", ".tar.bz2", ".tar.xz", ".tgz", ".tbz", ".txz", ".tar", ".zip"];

    public DateTimeOffset Now { get; } = now;

    public TokenRenderer Renderer { get; } = new(now, timeZone);

    public bool Evaluate(Condition condition, FileFacts facts) => condition switch
    {
        Condition.All all => all.Items.All(item => Evaluate(item, facts)),
        Condition.Any any => any.Items.Any(item => Evaluate(item, facts)),
        Condition.Not not => !Evaluate(not.Inner, facts),
        Condition.Name name => name.Match.Matches(facts.FileName),
        Condition.FileExtension extension => HasExtension(facts.FileName, extension.Extensions),
        Condition.Kind kind => facts.Kind == kind.Value,
        Condition.Size size => size.Match.Matches(facts.Size),
        Condition.Created created => created.Match.Matches(facts.Created, Now, timeZone),
        Condition.Modified modified => modified.Match.Matches(facts.Modified, Now, timeZone),
        Condition.Added added => added.Match.Matches(facts.Added ?? facts.Created, Now, timeZone),
        Condition.AgeDays age => facts.AgeReferenceDate is { } reference && age.Match.Matches((Now - reference).TotalDays),
        Condition.Tag tag => tag.Match.Matches(facts.Tags),
        Condition.Color color => facts.ColorLabel == color.Value,
        Condition.SourceUrl source => facts.SourceUrls.Any(source.Match.Matches),
        Condition.IsFolder isFolder => facts.IsDirectory == isFolder.Value,
        Condition.Duplicate duplicate => (facts.DuplicateOf is not null) == duplicate.Value,
        Condition.Contents contents => facts.TextContent is { } text && contents.Match.Matches(text),
        Condition.Taken taken => taken.Match.Matches(facts.Taken ?? facts.Created, Now, timeZone),
        Condition.LastOpened lastOpened => lastOpened.Match.Matches(facts.LastOpened, Now, timeZone),
        Condition.IsEmpty isEmpty => facts.IsEmpty == isEmpty.Value,
        _ => throw new InvalidOperationException($"Unknown condition {condition.GetType().Name}"),
    };

    /// <summary>Enabled rules that match, in order. Stops after the first match unless that rule says <c>continue_matching</c>.</summary>
    public IReadOnlyList<Rule> MatchingRules(IEnumerable<Rule> rules, FileFacts facts)
    {
        var matched = new List<Rule>();
        foreach (var rule in rules.Where(rule => rule.Enabled && Evaluate(rule.Condition, facts)))
        {
            matched.Add(rule);
            if (!rule.ContinueMatching)
            {
                break;
            }
        }
        return matched;
    }

    public IReadOnlyList<RuleMatch> Matches(IEnumerable<Rule> rules, FileFacts facts)
    {
        var current = facts;
        var result = new List<RuleMatch>();
        foreach (var rule in MatchingRules(rules, facts))
        {
            var steps = Plan(rule, current);
            result.Add(new RuleMatch(rule, steps));
            if (steps.LastOrDefault(step => step.Action is RuleAction.Move or RuleAction.Rename)?.Target is { } target)
            {
                current = current with { Path = target };
            }
            if (steps.Any(step => step.Action is RuleAction.Trash))
            {
                break;
            }
        }
        return result;
    }

    /// <summary>Resolves one action for a file. <paramref name="counter"/> fills <c>{counter}</c> in rename patterns.</summary>
    public PlannedStep Step(RuleAction action, FileFacts facts, int counter = 1)
    {
        var folder = Path.GetDirectoryName(facts.Path) ?? "";
        string Destination(string template) => PathTools.ResolveFolder(Renderer.Render(template, facts, counter), folder);

        var target = action switch
        {
            RuleAction.Move move => Path.Combine(Destination(move.Destination), facts.FileName),
            RuleAction.Copy copy => Path.Combine(Destination(copy.Destination), facts.FileName),
            RuleAction.Rename rename => Path.Combine(folder, PathTools.SanitizeFileName(Renderer.Render(rename.Pattern, facts, counter))),
            RuleAction.Archive archive => Path.Combine(Destination(archive.Destination), facts.FileName + ".zip"),
            RuleAction.Extract extract => Path.Combine(Destination(extract.Destination), ArchiveBaseName(facts.FileName)),
            // Windows only treats a file as a shortcut when it ends in .lnk.
            RuleAction.MakeAlias alias => Path.Combine(Destination(alias.Destination), facts.FileName + " alias.lnk"),
            _ => null,
        };
        return new PlannedStep(action, facts.Path, target);
    }

    public IReadOnlyList<PlannedStep> Plan(Rule rule, FileFacts facts)
    {
        var current = facts;
        var steps = new List<PlannedStep>();
        foreach (var action in rule.Actions)
        {
            var step = Step(action, current);
            switch (action)
            {
                case RuleAction.Move or RuleAction.Rename when step.Target is { } target:
                    current = current with { Path = target };
                    break;
                case RuleAction.AddTags add:
                    current = current with
                    {
                        Tags = new(current.Tags.Concat(add.Tags).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
                    };
                    break;
                case RuleAction.RemoveTags remove:
                    var removed = remove.Tags.Select(tag => tag.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
                    current = current with { Tags = new(current.Tags.Where(tag => !removed.Contains(tag.ToLowerInvariant()))) };
                    break;
                case RuleAction.SetColor color:
                    current = current with { ColorLabel = color.Color };
                    break;
            }
            steps.Add(step);
            if (action is RuleAction.Trash)
            {
                break;
            }
        }
        return steps;
    }

    /// <summary>The stored form: the home folder as <c>~</c>, with Windows separators. For showing a path use <see cref="PathTools.ForDisplay"/>.</summary>
    public static string Abbreviate(string path)
    {
        var home = PathTools.HomeDirectory.TrimEnd('\\', '/');
        if (string.Equals(path, home, StringComparison.OrdinalIgnoreCase))
        {
            return "~";
        }
        var isInsideHome = path.Length > home.Length
            && path.StartsWith(home, StringComparison.OrdinalIgnoreCase)
            && path[home.Length] is '\\' or '/';
        return PathTools.WithNativeSeparators(isInsideHome ? "~" + path[home.Length..] : path);
    }

    /// <summary><c>project-backup.tar.gz</c> becomes <c>project-backup</c> (the folder an archive is unpacked into).</summary>
    public static string ArchiveBaseName(string fileName)
    {
        foreach (var extension in ExtractableExtensions)
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && fileName.Length > extension.Length)
            {
                return fileName[..^extension.Length];
            }
        }
        var dot = fileName.LastIndexOf('.');
        return dot <= 0 || dot == fileName.Length - 1 ? fileName : fileName[..dot];
    }

    private static bool HasExtension(string fileName, IEnumerable<string> extensions)
    {
        var name = fileName.ToLowerInvariant();
        return extensions.Any(extension =>
        {
            var cleaned = extension.ToLowerInvariant().Trim('.', ' ');
            return cleaned.Length > 0 && name.EndsWith("." + cleaned, StringComparison.Ordinal);
        });
    }
}
