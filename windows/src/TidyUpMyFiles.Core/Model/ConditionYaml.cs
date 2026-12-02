using YamlDotNet.RepresentationModel;

namespace TidyUpMyFiles.Core.Model;

// Each condition is a one-key mapping (`- kind: image`); text and tag tests also accept a bare string.
internal static class ConditionYaml
{
    public static Condition Read(YamlNode node)
    {
        var map = YamlValues.AsMap(node);
        if (map.Keys.Count != 1)
        {
            throw new InvalidDataException("Each condition needs exactly one key (all, any, not, name, kind, ...)");
        }
        var key = map.Keys.First();
        var value = map.Required(key);
        return key switch
        {
            "all" => new Condition.All(YamlValues.AsList(value, Read)),
            "any" => new Condition.Any(YamlValues.AsList(value, Read)),
            "not" => new Condition.Not(Read(value)),
            "name" => new Condition.Name(ReadText(value)),
            "extension" => new Condition.FileExtension(YamlValues.TryAsStringList(value) ?? [YamlValues.AsString(value)]),
            "kind" => new Condition.Kind(YamlValues.AsEnum<FileKind>(value)),
            "size" => new Condition.Size(ReadNumber(value)),
            "created" => new Condition.Created(ReadDate(value)),
            "modified" => new Condition.Modified(ReadDate(value)),
            "added" => new Condition.Added(ReadDate(value)),
            "age_days" => new Condition.AgeDays(ReadNumber(value)),
            "tag" => new Condition.Tag(ReadTag(value)),
            "color" => new Condition.Color(ReadColor(value)),
            "source_url" => new Condition.SourceUrl(ReadText(value)),
            "is_folder" => new Condition.IsFolder(YamlValues.AsBool(value)),
            "duplicate" => new Condition.Duplicate(YamlValues.AsBool(value)),
            "contents" => new Condition.Contents(ReadText(value)),
            "taken" => new Condition.Taken(ReadDate(value)),
            "last_opened" => new Condition.LastOpened(ReadDate(value)),
            "empty" => new Condition.IsEmpty(YamlValues.AsBool(value)),
            _ => throw new InvalidDataException($"Unknown condition: {key}"),
        };
    }

    public static YamlNode Write(Condition condition)
    {
        var map = YamlNodes.Map();
        switch (condition)
        {
            case Condition.All all: map.Add("all", WriteList(all.Items)); break;
            case Condition.Any any: map.Add("any", WriteList(any.Items)); break;
            case Condition.Not not: map.Add("not", Write(not.Inner)); break;
            case Condition.Name name: map.Add("name", WriteText(name.Match)); break;
            case Condition.FileExtension extension: map.Add("extension", YamlNodes.TextList(extension.Extensions)); break;
            case Condition.Kind kind: map.Add("kind", YamlNodes.Text(YamlNames.ToYaml(kind.Value))); break;
            case Condition.Size size: map.Add("size", WriteNumber(size.Match)); break;
            case Condition.Created created: map.Add("created", WriteDate(created.Match)); break;
            case Condition.Modified modified: map.Add("modified", WriteDate(modified.Match)); break;
            case Condition.Added added: map.Add("added", WriteDate(added.Match)); break;
            case Condition.AgeDays ageDays: map.Add("age_days", WriteNumber(ageDays.Match)); break;
            case Condition.Tag tag: map.Add("tag", WriteTag(tag.Match)); break;
            case Condition.Color color: map.Add("color", YamlNodes.Text(YamlNames.ToYaml(color.Value))); break;
            case Condition.SourceUrl sourceUrl: map.Add("source_url", WriteText(sourceUrl.Match)); break;
            case Condition.IsFolder isFolder: map.Add("is_folder", YamlNodes.Flag(isFolder.Value)); break;
            case Condition.Duplicate duplicate: map.Add("duplicate", YamlNodes.Flag(duplicate.Value)); break;
            case Condition.Contents contents: map.Add("contents", WriteText(contents.Match)); break;
            case Condition.Taken taken: map.Add("taken", WriteDate(taken.Match)); break;
            case Condition.LastOpened lastOpened: map.Add("last_opened", WriteDate(lastOpened.Match)); break;
            case Condition.IsEmpty isEmpty: map.Add("empty", YamlNodes.Flag(isEmpty.Value)); break;
            default: throw new InvalidOperationException($"Unknown condition {condition.GetType().Name}");
        }
        return map;
    }

    public static ColorLabel ReadColor(YamlNode node)
    {
        if (YamlValues.TryAsInt(node) is { } number && Enum.IsDefined((ColorLabel)number))
        {
            return (ColorLabel)number;
        }
        var name = YamlValues.AsString(node);
        foreach (var label in Enum.GetValues<ColorLabel>())
        {
            if (string.Equals(YamlNames.ToYaml(label), name, StringComparison.OrdinalIgnoreCase))
            {
                return label;
            }
        }
        throw new InvalidDataException($"Unknown color: {name}");
    }

    private static YamlSequenceNode WriteList(IEnumerable<Condition> conditions) => new(conditions.Select(Write));

    private static TextMatch ReadText(YamlNode node)
    {
        if (node is YamlScalarNode)
        {
            return new TextMatch { Contains = YamlValues.AsString(node) };
        }
        var map = YamlValues.AsMap(node);
        return new TextMatch
        {
            Contains = Text(map, "contains"),
            StartsWith = Text(map, "starts_with"),
            EndsWith = Text(map, "ends_with"),
            EqualsText = Text(map, "equals"),
            Regex = Text(map, "regex"),
            Glob = Text(map, "glob"),
            CaseSensitive = map.Optional("case_sensitive") is { } flag && YamlValues.AsBool(flag),
        };
    }

    private static YamlMappingNode WriteText(TextMatch match)
    {
        var map = YamlNodes.Map();
        AddText(map, "contains", match.Contains);
        AddText(map, "starts_with", match.StartsWith);
        AddText(map, "ends_with", match.EndsWith);
        AddText(map, "equals", match.EqualsText);
        AddText(map, "regex", match.Regex);
        AddText(map, "glob", match.Glob);
        if (match.CaseSensitive)
        {
            map.Add("case_sensitive", YamlNodes.Flag(true));
        }
        return map;
    }

    private static NumberMatch ReadNumber(YamlNode node)
    {
        var map = YamlValues.AsMap(node);
        double? Bound(string key)
        {
            if (!map.Contains(key))
            {
                return null;
            }
            var value = map.Required(key);
            if (YamlValues.TryAsDouble(value) is { } number)
            {
                return number;
            }
            var text = YamlValues.AsString(value);
            return SizeParser.Parse(text) ?? throw new InvalidDataException($"Not a number: {text}");
        }
        return new NumberMatch
        {
            GreaterThan = Bound("gt"),
            AtLeast = Bound("gte"),
            LessThan = Bound("lt"),
            AtMost = Bound("lte"),
            EqualTo = Bound("eq"),
        };
    }

    private static YamlMappingNode WriteNumber(NumberMatch match)
    {
        var map = YamlNodes.Map();
        AddNumber(map, "gt", match.GreaterThan);
        AddNumber(map, "gte", match.AtLeast);
        AddNumber(map, "lt", match.LessThan);
        AddNumber(map, "lte", match.AtMost);
        AddNumber(map, "eq", match.EqualTo);
        return map;
    }

    private static DateMatch ReadDate(YamlNode node)
    {
        var map = YamlValues.AsMap(node);
        return new DateMatch
        {
            Before = Text(map, "before"),
            After = Text(map, "after"),
            OlderThanDays = Days(map, "older_than_days"),
            NewerThanDays = Days(map, "newer_than_days"),
        };
    }

    private static YamlMappingNode WriteDate(DateMatch match)
    {
        var map = YamlNodes.Map();
        AddText(map, "before", match.Before);
        AddText(map, "after", match.After);
        AddNumber(map, "older_than_days", match.OlderThanDays);
        AddNumber(map, "newer_than_days", match.NewerThanDays);
        return map;
    }

    private static TagMatch ReadTag(YamlNode node)
    {
        if (node is YamlScalarNode)
        {
            return new TagMatch { Has = YamlValues.AsString(node) };
        }
        var map = YamlValues.AsMap(node);
        return new TagMatch { Has = Text(map, "has"), Lacks = Text(map, "lacks") };
    }

    private static YamlMappingNode WriteTag(TagMatch match)
    {
        var map = YamlNodes.Map();
        AddText(map, "has", match.Has);
        AddText(map, "lacks", match.Lacks);
        return map;
    }

    private static string? Text(YamlMap map, string key) =>
        map.Optional(key) is { } node ? YamlValues.AsString(node) : null;

    private static double? Days(YamlMap map, string key) =>
        map.Optional(key) is { } node ? YamlValues.AsDouble(node) : null;

    private static void AddText(YamlMappingNode map, string key, string? value)
    {
        if (value is not null)
        {
            map.Add(key, YamlNodes.Text(value));
        }
    }

    private static void AddNumber(YamlMappingNode map, string key, double? value)
    {
        if (value is { } number)
        {
            map.Add(key, YamlNodes.Number(number));
        }
    }
}
