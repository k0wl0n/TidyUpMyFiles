using System.Globalization;
using System.Text.Json;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Runs the engine cases in <c>shared/fixtures/engine</c>; the macOS tests run the same files.</summary>
public class GoldenFixtureTests
{
    private static readonly string EngineFolder = Path.Combine(AppContext.BaseDirectory, "fixtures", "engine");

    public static TheoryData<string> FixtureNames()
    {
        var names = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(EngineFolder, "*.json").Order(StringComparer.Ordinal))
        {
            names.Add(Path.GetFileName(file));
        }
        return names;
    }

    [Fact]
    public void FixturesAreFound() => Assert.True(Directory.GetFiles(EngineFolder, "*.json").Length >= 20);

    [Theory]
    [MemberData(nameof(FixtureNames))]
    public void EveryEngineFixturePasses(string fileName)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(EngineFolder, fileName)));
        var root = document.RootElement;

        var now = DateTimeOffset.Parse(root.GetProperty("now").GetString()!, CultureInfo.InvariantCulture);
        var zoneName = root.GetProperty("timeZone").GetString()!;
        var zone = zoneName == "UTC" ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(zoneName);
        var engine = new RuleEngine(now, zone);
        var facts = ReadFacts(root.GetProperty("facts"));
        var config = RulesYaml.Decode(root.GetProperty("rulesYaml").GetString()!);
        var rules = config.Folders.SelectMany(folder => folder.Rules).ToList();

        var actual = engine.Matches(rules, facts);

        var expected = root.GetProperty("expected").EnumerateArray().ToList();
        Assert.Equal(expected.Select(item => item.GetProperty("rule").GetString()), actual.Select(item => item.Rule.Name));
        for (var index = 0; index < expected.Count; index++)
        {
            var expectedSteps = expected[index].GetProperty("steps").EnumerateArray().ToList();
            var actualSteps = actual[index].Steps;
            Assert.Equal(
                expectedSteps.Select(step => step.GetProperty("verb").GetString()),
                actualSteps.Select(step => step.Action.Verb));
            for (var stepIndex = 0; stepIndex < expectedSteps.Count; stepIndex++)
            {
                var step = expectedSteps[stepIndex];
                var target = step.TryGetProperty("windowsTarget", out var windows) ? windows.GetString()
                    : step.TryGetProperty("target", out var value) ? value.GetString() : null;
                Assert.Equal(target is null ? null : Native(target), actualSteps[stepIndex].Target);
            }
        }
    }

    // "~/Pictures/x" becomes this machine's home folder with native separators.
    private static string Native(string path) => Path.GetFullPath(PathTools.ExpandTilde(path));

    private static FileFacts ReadFacts(JsonElement element)
    {
        string? Text(string name) => element.TryGetProperty(name, out var value) ? value.GetString() : null;
        DateTimeOffset? Date(string name) =>
            Text(name) is { } text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null;
        string[] List(string name) =>
            element.TryGetProperty(name, out var value) ? [.. value.EnumerateArray().Select(item => item.GetString()!)] : [];
        bool Flag(string name) => element.TryGetProperty(name, out var value) && value.GetBoolean();

        return new FileFacts(Native(Text("path")!))
        {
            IsDirectory = Flag("isDirectory"),
            Size = element.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
            Created = Date("created"),
            Modified = Date("modified"),
            Added = Date("added"),
            Tags = new(List("tags")),
            ColorLabel = Text("colorLabel") is { } color ? Enum.Parse<ColorLabel>(color, ignoreCase: true) : ColorLabel.None,
            SourceUrls = new(List("sourceURLs")),
            Taken = Date("taken"),
            LastOpened = Date("lastOpened"),
            IsEmpty = Flag("isEmpty"),
            TextContent = Text("textContent"),
            DuplicateOf = Text("duplicateOf") is { } duplicate ? Native(duplicate) : null,
        };
    }
}
