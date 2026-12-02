using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace TidyUpMyFiles.Core.Model;

/// <summary>A mapping node read key by key, so unknown keys and error texts behave like the Mac app.</summary>
internal sealed class YamlMap
{
    private readonly Dictionary<string, YamlNode> entries = [];

    public YamlMap(YamlMappingNode node)
    {
        foreach (var (key, value) in node.Children)
        {
            if (key is YamlScalarNode scalar && scalar.Value is not null)
            {
                entries[scalar.Value] = value;
            }
        }
    }

    public IReadOnlyCollection<string> Keys => entries.Keys;

    public bool Contains(string key) => entries.ContainsKey(key);

    public YamlNode Required(string key) =>
        entries.TryGetValue(key, out var node)
            ? node
            : throw new InvalidDataException($"No value associated with key \"{key}\".");

    /// <summary>The value for <paramref name="key"/>, or null when it is missing or empty.</summary>
    public YamlNode? Optional(string key) =>
        entries.TryGetValue(key, out var node) && !YamlValues.IsNull(node) ? node : null;
}

internal static class YamlValues
{
    // The spellings Yams reads as booleans: lowercase, capitalized or all caps.
    private static readonly string[] TrueWords = ["true", "True", "TRUE", "yes", "Yes", "YES", "on", "On", "ON"];
    private static readonly string[] FalseWords = ["false", "False", "FALSE", "no", "No", "NO", "off", "Off", "OFF"];
    private static readonly string[] NullWords = ["", "~", "null"];

    public static bool IsNull(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain } scalar
        && NullWords.Contains(scalar.Value ?? "", StringComparer.OrdinalIgnoreCase);

    public static YamlMap AsMap(YamlNode node) =>
        node is YamlMappingNode mapping ? new YamlMap(mapping) : throw Mismatch("a mapping", node);

    public static string AsString(YamlNode node) =>
        node is YamlScalarNode { Value: { } value } ? value : throw Mismatch("String", node);

    public static bool AsBool(YamlNode node) => TryAsBool(node) ?? throw Mismatch("Bool", node);

    public static bool? TryAsBool(YamlNode node)
    {
        // A quoted "yes" is text, not a boolean.
        if (node is not YamlScalarNode { Value: { } value, Style: ScalarStyle.Plain })
        {
            return null;
        }
        if (TrueWords.Contains(value, StringComparer.Ordinal))
        {
            return true;
        }
        return FalseWords.Contains(value, StringComparer.Ordinal) ? false : null;
    }

    public static double AsDouble(YamlNode node) =>
        TryAsDouble(node) ?? throw Mismatch("Double", node);

    public static double? TryAsDouble(YamlNode node) =>
        node is YamlScalarNode { Value: { } value } ? SizeParser.TryParseNumber(value) : null;

    public static int AsInt(YamlNode node) => TryAsInt(node) ?? throw Mismatch("Int", node);

    public static int? TryAsInt(YamlNode node) =>
        node is YamlScalarNode { Value: { } value } && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    public static EquatableList<T> AsList<T>(YamlNode node, Func<YamlNode, T> read) =>
        node is YamlSequenceNode sequence ? [.. sequence.Children.Select(read)] : throw Mismatch("an array", node);

    public static EquatableList<string>? TryAsStringList(YamlNode node) =>
        node is YamlSequenceNode sequence && sequence.Children.All(child => child is YamlScalarNode)
            ? [.. sequence.Children.Select(AsString)]
            : null;

    public static T AsEnum<T>(YamlNode node)
        where T : struct, Enum
    {
        var text = AsString(node);
        foreach (var value in Enum.GetValues<T>())
        {
            if (YamlNames.ToYaml(value) == text)
            {
                return value;
            }
        }
        throw new InvalidDataException($"Cannot initialize {typeof(T).Name} from invalid String value {text}");
    }

    private static InvalidDataException Mismatch(string expected, YamlNode found)
    {
        var kind = found switch
        {
            YamlMappingNode => "a dictionary",
            YamlSequenceNode => "an array",
            _ => "a scalar",
        };
        return new InvalidDataException($"Expected to decode {expected} but found {kind} instead.");
    }
}

/// <summary>Builds YAML nodes with the same shapes the Mac app writes.</summary>
internal static class YamlNodes
{
    private static readonly string[] AmbiguousWords =
        ["true", "false", "yes", "no", "on", "off", "y", "n", "null", "~", ".inf", "-.inf", ".nan"];

    public static YamlScalarNode Text(string text) =>
        new(text) { Style = LooksLikeAnotherType(text) ? ScalarStyle.DoubleQuoted : ScalarStyle.Any };

    public static YamlScalarNode Flag(bool value) => new(value ? "true" : "false");

    public static YamlScalarNode Int(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Writes whole numbers as integers so YAML shows <c>7</c>, not <c>7.0</c>.</summary>
    public static YamlScalarNode Number(double value) =>
        new(value == Math.Round(value) && Math.Abs(value) < 9e15
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture));

    public static YamlSequenceNode TextList(IEnumerable<string> items) => new(items.Select(item => (YamlNode)Text(item)));

    public static YamlMappingNode Map() => new();

    public static void Add(this YamlMappingNode map, string key, YamlNode value) => map.Add(new YamlScalarNode(key), value);

    private static bool LooksLikeAnotherType(string text) =>
        text.Length == 0
        || AmbiguousWords.Contains(text, StringComparer.OrdinalIgnoreCase)
        || SizeParser.TryParseNumber(text) is not null
        || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("0o", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("0b", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The lowercase names enums have in YAML files.</summary>
internal static class YamlNames
{
    public static string ToYaml<T>(T value)
        where T : struct, Enum =>
        (object)value is ConflictPolicy.RenameExisting ? "rename_existing" : value.ToString().ToLowerInvariant();
}
