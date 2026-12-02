using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace TidyUpMyFiles.Core.Model;

/// <summary>Reads and writes rules.yaml. The file format is shared with the Mac app.</summary>
public static class RulesYaml
{
    private const string Header = "# TidyUpMyFiles rules — edit in the app or by hand. Docs: README.md\n";

    public static RulesConfig Decode(string text) => ReadConfig(YamlDocuments.ParseRoot(text));

    public static string Encode(RulesConfig config) => Header + YamlDocuments.Emit(WriteConfig(config));

    private static RulesConfig ReadConfig(YamlNode? root)
    {
        if (root is null)
        {
            return new RulesConfig();
        }
        var map = YamlValues.AsMap(root);
        return new RulesConfig(
            map.Optional("version") is { } version ? YamlValues.AsInt(version) : 1,
            map.Optional("folders") is { } folders ? YamlValues.AsList(folders, ReadFolder) : []);
    }

    private static YamlMappingNode WriteConfig(RulesConfig config)
    {
        var map = YamlNodes.Map();
        map.Add("version", YamlNodes.Int(config.Version));
        map.Add("folders", new YamlSequenceNode(config.Folders.Select(WriteFolder)));
        return map;
    }

    private static WatchedFolder ReadFolder(YamlNode node)
    {
        var map = YamlValues.AsMap(node);
        return new WatchedFolder(
            YamlValues.AsString(map.Required("path")),
            Flag(map, "enabled", true),
            Flag(map, "subfolders", false),
            map.Optional("exclude") is { } exclude ? YamlValues.AsList(exclude, YamlValues.AsString) : [],
            map.Optional("rules") is { } rules ? YamlValues.AsList(rules, ReadRule) : []);
    }

    private static YamlNode WriteFolder(WatchedFolder folder)
    {
        var map = YamlNodes.Map();
        map.Add("path", YamlNodes.Text(folder.Path));
        map.Add("enabled", YamlNodes.Flag(folder.Enabled));
        if (folder.IncludeSubfolders)
        {
            map.Add("subfolders", YamlNodes.Flag(true));
        }
        if (folder.Exclude.Count > 0)
        {
            map.Add("exclude", YamlNodes.TextList(folder.Exclude));
        }
        map.Add("rules", new YamlSequenceNode(folder.Rules.Select(WriteRule)));
        return map;
    }

    private static Rule ReadRule(YamlNode node)
    {
        var map = YamlValues.AsMap(node);
        return new Rule(
            YamlValues.AsString(map.Required("name")),
            ConditionYaml.Read(map.Required("when")),
            YamlValues.AsList(map.Required("do"), ReadAction),
            Flag(map, "enabled", true),
            map.Optional("mode") is { } mode ? YamlValues.AsEnum<RuleMode>(mode) : RuleMode.Preview,
            Flag(map, "continue_matching", false),
            Flag(map, "allow_overwrite", false),
            map.Optional("template") is { } template ? YamlValues.AsString(template) : null);
    }

    private static YamlNode WriteRule(Rule rule)
    {
        var map = YamlNodes.Map();
        map.Add("name", YamlNodes.Text(rule.Name));
        map.Add("enabled", YamlNodes.Flag(rule.Enabled));
        map.Add("mode", YamlNodes.Text(YamlNames.ToYaml(rule.Mode)));
        if (rule.ContinueMatching)
        {
            map.Add("continue_matching", YamlNodes.Flag(true));
        }
        if (rule.AllowOverwrite)
        {
            map.Add("allow_overwrite", YamlNodes.Flag(true));
        }
        map.Add("when", ConditionYaml.Write(rule.Condition));
        map.Add("do", new YamlSequenceNode(rule.Actions.Select(WriteAction)));
        if (rule.TemplateId is not null)
        {
            map.Add("template", YamlNodes.Text(rule.TemplateId));
        }
        return map;
    }

    private static readonly string[] Verbs =
        ["move", "copy", "rename", "add_tags", "remove_tags", "set_color", "trash", "open", "shell", "archive", "extract", "alias", "shortcut"];

    private static RuleAction ReadAction(YamlNode node)
    {
        var map = YamlValues.AsMap(node);
        var createFolders = Flag(map, "create_folders", true);
        var onConflict = map.Optional("on_conflict") is { } policy ? YamlValues.AsEnum<ConflictPolicy>(policy) : ConflictPolicy.Rename;
        var present = Verbs.Where(map.Contains).ToList();
        if (present.Count != 1)
        {
            throw new InvalidDataException($"Each action needs exactly one of: {string.Join(", ", Verbs)}");
        }
        var verb = present[0];
        var value = map.Required(verb);
        return verb switch
        {
            "move" => new RuleAction.Move(YamlValues.AsString(value), createFolders, onConflict),
            "copy" => new RuleAction.Copy(YamlValues.AsString(value), createFolders, onConflict),
            "rename" => new RuleAction.Rename(YamlValues.AsString(value), onConflict),
            "add_tags" => new RuleAction.AddTags(TagList(value)),
            "remove_tags" => new RuleAction.RemoveTags(TagList(value)),
            "set_color" => new RuleAction.SetColor(ConditionYaml.ReadColor(value)),
            "trash" => new RuleAction.Trash(),
            "open" => new RuleAction.Open(),
            "archive" => new RuleAction.Archive(BesideOrFolder(value), onConflict),
            "extract" => new RuleAction.Extract(BesideOrFolder(value), onConflict),
            "alias" => new RuleAction.MakeAlias(YamlValues.AsString(value)),
            "shortcut" => new RuleAction.RunShortcut(YamlValues.AsString(value)),
            _ => new RuleAction.Shell(YamlValues.AsString(value)),
        };
    }

    private static YamlNode WriteAction(RuleAction action)
    {
        var map = YamlNodes.Map();
        switch (action)
        {
            case RuleAction.Move move:
                WriteMoveOrCopy(map, move.Verb, move.Destination, move.CreateFolders, move.OnConflict);
                break;
            case RuleAction.Copy copy:
                WriteMoveOrCopy(map, copy.Verb, copy.Destination, copy.CreateFolders, copy.OnConflict);
                break;
            case RuleAction.Rename rename:
                map.Add("rename", YamlNodes.Text(rename.Pattern));
                map.Add("on_conflict", YamlNodes.Text(YamlNames.ToYaml(rename.OnConflict)));
                break;
            case RuleAction.AddTags addTags:
                map.Add(addTags.Verb, YamlNodes.TextList(addTags.Tags));
                break;
            case RuleAction.RemoveTags removeTags:
                map.Add(removeTags.Verb, YamlNodes.TextList(removeTags.Tags));
                break;
            case RuleAction.SetColor setColor:
                map.Add("set_color", YamlNodes.Text(YamlNames.ToYaml(setColor.Color)));
                break;
            case RuleAction.Trash:
                map.Add("trash", YamlNodes.Flag(true));
                break;
            case RuleAction.Open:
                map.Add("open", YamlNodes.Flag(true));
                break;
            case RuleAction.Shell shell:
                map.Add("shell", YamlNodes.Text(shell.Script));
                break;
            case RuleAction.Archive archive:
                WriteBesideOrFolder(map, archive.Verb, archive.Destination, archive.OnConflict);
                break;
            case RuleAction.Extract extract:
                WriteBesideOrFolder(map, extract.Verb, extract.Destination, extract.OnConflict);
                break;
            case RuleAction.MakeAlias makeAlias:
                map.Add("alias", YamlNodes.Text(makeAlias.Destination));
                break;
            case RuleAction.RunShortcut runShortcut:
                map.Add("shortcut", YamlNodes.Text(runShortcut.ShortcutName));
                break;
            default:
                throw new InvalidOperationException($"Unknown action {action.GetType().Name}");
        }
        return map;
    }

    private static void WriteMoveOrCopy(YamlMappingNode map, string verb, string destination, bool createFolders, ConflictPolicy onConflict)
    {
        map.Add(verb, YamlNodes.Text(destination));
        if (!createFolders)
        {
            map.Add("create_folders", YamlNodes.Flag(false));
        }
        map.Add("on_conflict", YamlNodes.Text(YamlNames.ToYaml(onConflict)));
    }

    private static void WriteBesideOrFolder(YamlMappingNode map, string verb, string destination, ConflictPolicy onConflict)
    {
        map.Add(verb, destination.Length == 0 ? YamlNodes.Flag(true) : YamlNodes.Text(destination));
        map.Add("on_conflict", YamlNodes.Text(YamlNames.ToYaml(onConflict)));
    }

    private static bool Flag(YamlMap map, string key, bool fallback) =>
        map.Optional(key) is { } node ? YamlValues.AsBool(node) : fallback;

    private static EquatableList<string> TagList(YamlNode node) => YamlValues.TryAsStringList(node) ?? [YamlValues.AsString(node)];

    // `archive: true` / `extract: true` work beside the file; a string names the folder.
    private static string BesideOrFolder(YamlNode node) => YamlValues.TryAsBool(node) is null ? YamlValues.AsString(node) : "";
}

/// <summary>Parses and emits YAML text, turning parser errors into <see cref="InvalidDataException"/>.</summary>
internal static class YamlDocuments
{
    public static YamlNode? ParseRoot(string text)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
        var root = stream.Documents.Count == 0 ? null : stream.Documents[0].RootNode;
        return root is null || YamlValues.IsNull(root) ? null : root;
    }

    public static string Emit(YamlNode root)
    {
        var writer = new StringWriter { NewLine = "\n" };
        var settings = EmitterSettings.Default.WithBestWidth(int.MaxValue).WithNewLine("\n");
        new YamlStream(new YamlDocument(root)).Save(new Emitter(writer, settings), false);
        // YamlDotNet closes the document with "..."; the Mac app does not.
        var text = writer.ToString();
        return text.EndsWith("...\n", StringComparison.Ordinal) ? text[..^4] : text;
    }
}
