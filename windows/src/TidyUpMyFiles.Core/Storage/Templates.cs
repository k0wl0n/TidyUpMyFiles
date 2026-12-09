using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Storage;

/// <summary>A ready-made rule. Each starts in preview mode, like every new rule.</summary>
public sealed record Template(string Id, string Title, string Detail, string FolderPath, Rule Rule);

/// <summary>Ready-made rules. Same ids, titles and rules as the Mac app's Templates.swift.</summary>
public static class Templates
{
    public static IReadOnlyList<Template> All => [.. Catalog().Select(template => template with { Rule = template.Rule with { TemplateId = template.Id } })];

    /// <summary>Windows calls the folder Videos, the Mac calls it Movies.</summary>
    private static string VideosDestination => OperatingSystem.IsWindows() ? Native("~/Videos/Downloads") : "~/Movies/Downloads";

    private static string Downloads => Native("~/Downloads");

    /// <summary>The catalog is written with <c>/</c> like the Mac's; Windows stores and shows <c>\</c>.</summary>
    private static string Native(string path) => PathTools.WithNativeSeparators(path);

    /// <summary>The card texts show real folders such as C:/Users/you/Pictures, never <c>~</c>; rules.yaml keeps <c>~</c>.</summary>
    private static string Shown(string path) => PathTools.ForDisplay(Native(path));

    private static string BinName => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    /// <summary>A Downloads rule that sends one kind of file to its own folder.</summary>
    private static Template SortByKind(string id, string title, FileKind kind, string destination) =>
        new(id, title, $"{kind.Title()} files in Downloads → {Shown(destination)}", Downloads,
            new Rule(title, new Condition.Kind(kind), [new RuleAction.Move(Native(destination), true, ConflictPolicy.Rename)]));

    /// <summary>
    /// In priority order: rules higher up win when several match, so duplicates go before anything is
    /// sorted by kind, and the dated archive only catches what nothing else recognised.
    /// </summary>
    private static List<Template> Catalog()
    {
        var screenshotFolder = ScreenshotLocation.FolderPath;
        var savedBy = OperatingSystem.IsWindows() ? "Windows" : "Mac";
        var videosFolder = VideosDestination;
        return
        [
            new("duplicates", "Duplicate downloads",
                $"Exact copies of a file already in Downloads → {BinName} (the earliest copy stays)",
                Downloads,
                new Rule("Duplicate downloads",
                    new Condition.All([new Condition.Duplicate(true), new Condition.IsFolder(false)]),
                    [new RuleAction.Trash()])),
            new("screenshots", "Screenshots",
                $"Screenshots in {Shown(screenshotFolder)} (where your {savedBy} saves them) → {Shown("~/Pictures/Screenshots/year-month")}",
                screenshotFolder,
                new Rule("Screenshots",
                    new Condition.All([
                        new Condition.Any([
                            new Condition.Name(new TextMatch { StartsWith = "Screenshot" }),
                            new Condition.Name(new TextMatch { StartsWith = "Screen Shot" }),
                        ]),
                        new Condition.Kind(FileKind.Image),
                    ]),
                    [new RuleAction.Move(Native("~/Pictures/Screenshots/{added.year}-{added.month}"), true, ConflictPolicy.Rename)])),
            new("old-installers", "Old installers",
                $".dmg, .pkg, .exe, .msi and .msix in Downloads older than 7 days → {BinName}",
                Downloads,
                new Rule("Old installers",
                    new Condition.All([
                        new Condition.FileExtension(["dmg", "pkg", "exe", "msi", "msix"]),
                        new Condition.AgeDays(new NumberMatch { GreaterThan = 7 }),
                    ]),
                    [new RuleAction.Trash()])),
            new("images", "Images", $"Images in Downloads → {Shown("~/Pictures/Downloads")}", Downloads,
                new Rule("Images", new Condition.Kind(FileKind.Image),
                    [new RuleAction.Move(Native("~/Pictures/Downloads"), true, ConflictPolicy.Rename)])),
            new("pdf", "PDF files", $"PDFs in Downloads → {Shown("~/Documents/PDF")}", Downloads,
                new Rule("PDF files", new Condition.Kind(FileKind.Pdf),
                    [new RuleAction.Move(Native("~/Documents/PDF"), true, ConflictPolicy.Rename)])),
            SortByKind("documents", "Word & text documents", FileKind.Document, "~/Documents/Docs"),
            SortByKind("spreadsheets", "Spreadsheets", FileKind.Spreadsheet, "~/Documents/Spreadsheets"),
            SortByKind("presentations", "Presentations", FileKind.Presentation, "~/Documents/Presentations"),
            SortByKind("videos", "Videos", FileKind.Video, videosFolder),
            SortByKind("audio", "Music & audio", FileKind.Audio, "~/Music/Downloads"),
            SortByKind("code", "Code & data files", FileKind.Code, "~/Documents/Code & Data"),
            SortByKind("ebooks", "E-books", FileKind.Ebook, "~/Documents/Books"),
            SortByKind("fonts", "Fonts", FileKind.Font, "~/Documents/Fonts"),
            new("archives", "Archives", $".zip, .tar.gz and .7z in Downloads → {Shown("~/Downloads/Archives")}", Downloads,
                new Rule("Archives",
                    new Condition.All([new Condition.FileExtension(["zip", "tar.gz", "tgz", "7z"]), new Condition.IsFolder(false)]),
                    [new RuleAction.Move(Native("~/Downloads/Archives"), true, ConflictPolicy.Rename)])),
            new("old-downloads", "Everything else, after 30 days",
                $"Files nothing above recognises, older than 30 days → {Shown("~/Archive/Downloads/year-month")}",
                Downloads,
                new Rule("Old downloads",
                    new Condition.All([new Condition.IsFolder(false), new Condition.AgeDays(new NumberMatch { GreaterThan = 30 })]),
                    [new RuleAction.Move(Native("~/Archive/Downloads/{added.year}-{added.month}"), true, ConflictPolicy.Rename)])),
        ];
    }

    private static int FolderIndex(string folderPath, RulesConfig config)
    {
        var path = PathTools.ExpandTilde(folderPath);
        return config.Folders.ToList().FindIndex(folder => PathTools.SamePath(PathTools.ExpandTilde(folder.Path), path));
    }

    private static RulesConfig WithRules(RulesConfig config, int folder, IEnumerable<Rule> rules)
    {
        var folders = config.Folders.ToArray();
        folders[folder] = folders[folder] with { Rules = rules.ToArray() };
        return config with { Folders = folders };
    }

    /// <summary>
    /// Rules added before rules remembered their template: same name, conditions and actions as a template
    /// in the template's folder get its id back, so "Turn Them On" and upgrades include them.
    /// The person's on/off and preview/live choices are kept. Also returns how many were recognised.
    /// </summary>
    public static (RulesConfig Config, int Adopted) AdoptLegacyRules(RulesConfig config)
    {
        var adopted = 0;
        foreach (var template in All)
        {
            var folder = FolderIndex(template.FolderPath, config);
            if (folder < 0)
            {
                continue;
            }

            var rules = config.Folders[folder].Rules.Select(rule =>
            {
                var recognised = rule.TemplateId is null && rule.Name == template.Rule.Name
                    && ((rule.Condition.Equals(template.Rule.Condition) && SameActions(rule.Actions, template.Rule.Actions))
                        || IsPreviousVersion(rule, template.Id));
                if (!recognised)
                {
                    return rule;
                }

                adopted++;
                return rule with { TemplateId = template.Id };
            }).ToList();
            config = WithRules(config, folder, rules);
        }

        return (config, adopted);
    }

    /// <summary>True when the template's rule is already in its folder, or in <paramref name="folderPath"/> when given (by template id, or an identical rule).</summary>
    public static bool IsInstalled(Template template, RulesConfig config, string? folderPath = null)
    {
        var index = FolderIndex(folderPath ?? template.FolderPath, config);
        return index >= 0
            && config.Folders[index].Rules.Any(rule => rule.TemplateId == template.Id
                || (rule.IsSameRule(template.Rule with { Actions = rule.Actions }) && SameActions(rule.Actions, template.Rule.Actions))
                || (rule.TemplateId is null && rule.Name == template.Rule.Name && IsPreviousVersion(rule, template.Id)));
    }

    /// <summary>
    /// Adds a template's rule to its folder (creating the folder entry if needed), once.
    /// Rules keep the catalog's priority order. <c>Added</c> is false if it was already there.
    /// </summary>
    public static (RulesConfig Config, bool Added) Install(Template template, RulesConfig config, string? folderPath = null)
    {
        var target = folderPath ?? template.FolderPath;
        if (IsInstalled(template, config, target))
        {
            return (config, false);
        }

        var rule = template.Rule with { Id = Guid.NewGuid() };
        var index = FolderIndex(target, config);
        if (index < 0)
        {
            config = config with { Folders = [.. config.Folders, new WatchedFolder(target)] };
            index = config.Folders.Count - 1;
        }

        var rules = config.Folders[index].Rules.ToList();
        // Keep ready-made rules in catalog order: insert before the first one that comes later.
        var order = Catalog().Select(entry => entry.Id).ToList();
        var myPosition = order.IndexOf(template.Id) is var found and >= 0 ? found : order.Count;
        var laterRule = rules.FindIndex(existing =>
            existing.TemplateId is { } id && order.IndexOf(id) is var position and >= 0 && position > myPosition);
        rules.Insert(laterRule >= 0 ? laterRule : rules.Count, rule);
        return (WithRules(config, index, rules), true);
    }

    /// <summary>The card text on a folder's page: the page already names the folder, so the text leaves it out, with short paths.</summary>
    public static string FolderPageDetail(Template template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var savedBy = OperatingSystem.IsWindows() ? "Windows" : "Mac";
        var text = template.Detail
            .Replace("already in Downloads", "already here", StringComparison.Ordinal)
            .Replace($" in {Shown(ScreenshotLocation.FolderPath)} (where your {savedBy} saves them)", "", StringComparison.Ordinal)
            .Replace(" in Downloads", "", StringComparison.Ordinal);
        return PathTools.WithoutHome(text);
    }

    /// <summary>Adds each template's rule to <paramref name="folderPath"/> once, in catalog order. Also returns how many were added.</summary>
    public static (RulesConfig Config, int Added) InstallMany(IEnumerable<Template> templates, RulesConfig config, string folderPath)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var added = 0;
        foreach (var template in templates)
        {
            var result = Install(template, config, folderPath);
            config = result.Config;
            added += result.Added ? 1 : 0;
        }

        return (config, added);
    }

    private sealed record PreviousVersion(Condition Condition, EquatableList<RuleAction> Actions);

    /// <summary>
    /// Earlier versions of ready-made rules, by template id. A rule still exactly like one of these was never
    /// edited by the person, so it can safely take the current version.
    /// </summary>
    private static IEnumerable<PreviousVersion> PreviousVersions(string templateId)
    {
        switch (templateId)
        {
            case "old-downloads":
                yield return new PreviousVersion(
                    new Condition.All([new Condition.IsFolder(false), new Condition.AgeDays(new NumberMatch { GreaterThan = 30 })]),
                    [new RuleAction.Move("~/Archive/Downloads/{added.year}", true, ConflictPolicy.Rename)]);
                break;
            case "old-installers":
                yield return new PreviousVersion(
                    new Condition.All([new Condition.FileExtension(["dmg", "pkg"]), new Condition.AgeDays(new NumberMatch { GreaterThan = 7 })]),
                    [new RuleAction.Trash()]);
                break;
            case "videos" when OperatingSystem.IsWindows():
                // A rules.yaml shared from the Mac points at Movies.
                yield return new PreviousVersion(new Condition.Kind(FileKind.Video),
                    [new RuleAction.Move("~/Movies/Downloads", true, ConflictPolicy.Rename)]);
                break;
        }
    }

    private static bool IsPreviousVersion(Rule rule, string templateId) =>
        PreviousVersions(templateId).Any(old => old.Condition.Equals(rule.Condition) && SameActions(old.Actions, rule.Actions));

    /// <summary>Equal actions, reading <c>~/Documents/PDF</c> (from the Mac or an older version) the same as <c>~\Documents\PDF</c>.</summary>
    private static bool SameActions(EquatableList<RuleAction> first, EquatableList<RuleAction> second) =>
        WithNativeSeparators(first).Equals(WithNativeSeparators(second));

    private static EquatableList<RuleAction> WithNativeSeparators(EquatableList<RuleAction> actions) =>
        [.. actions.Select(action => action is RuleAction.Move move ? move with { Destination = Native(move.Destination) } : action)];

    /// <summary>
    /// Brings untouched ready-made rules up to date (keeping their on/off and preview/live choice).
    /// Also returns the titles of the rules that changed.
    /// </summary>
    public static (RulesConfig Config, IReadOnlyList<string> Upgraded) UpgradeUntouched(RulesConfig config)
    {
        List<string> upgraded = [];
        var current = All;
        var folders = config.Folders.Select(folder => folder with
        {
            Rules = folder.Rules.Select(rule =>
            {
                if (rule.TemplateId is not { } id || !IsPreviousVersion(rule, id)
                    || current.FirstOrDefault(template => template.Id == id) is not { } template)
                {
                    return rule;
                }

                upgraded.Add(template.Title);
                return rule with { Actions = template.Rule.Actions, Condition = template.Rule.Condition };
            }).ToArray(),
        }).ToArray();
        return (config with { Folders = folders }, upgraded);
    }

    /// <summary>Adds every recommended rule that isn't there yet. Also returns how many were added.</summary>
    public static (RulesConfig Config, int Added) InstallRecommended(RulesConfig config)
    {
        var added = 0;
        foreach (var template in All)
        {
            var result = Templates.Install(template, config);
            config = result.Config;
            added += result.Added ? 1 : 0;
        }

        return (config, added);
    }

    /// <summary>Recommended rules that exist but still only preview.</summary>
    public static int RecommendedInPreview(RulesConfig config) =>
        config.Folders.SelectMany(folder => folder.Rules)
            .Count(rule => rule.TemplateId is not null && rule.Enabled && rule.Mode == RuleMode.Preview);

    /// <summary>Turns every enabled recommended rule live. Also returns how many changed.</summary>
    public static (RulesConfig Config, int Changed) MakeRecommendedLive(RulesConfig config)
    {
        var changed = 0;
        var folders = config.Folders.Select(folder => folder with
        {
            Rules = folder.Rules.Select(rule =>
            {
                if (rule.TemplateId is null || !rule.Enabled || rule.Mode != RuleMode.Preview)
                {
                    return rule;
                }

                changed++;
                return rule with { Mode = RuleMode.Live };
            }).ToArray(),
        }).ToArray();
        return (config with { Folders = folders }, changed);
    }
}

/// <summary>
/// Where new screenshots are saved. Windows saves Win+PrintScreen shots to Pictures\Screenshots; the Mac app
/// reads its own setting. <c>TIDYUP_SCREENSHOT_FOLDER</c> overrides both (used by tests).
/// </summary>
public static class ScreenshotLocation
{
    public static string FolderPath =>
        Environment.GetEnvironmentVariable("TIDYUP_SCREENSHOT_FOLDER") is { Length: > 0 } overridden
            ? overridden
            : OperatingSystem.IsWindows() ? @"~\Pictures\Screenshots" : "~/Desktop";
}
