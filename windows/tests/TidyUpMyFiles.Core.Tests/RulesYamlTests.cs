using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

public class RulesYamlTests
{
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "fixtures", "rules");

    private static string ReadFixture(params string[] parts) =>
        File.ReadAllText(Path.Combine([FixtureRoot, .. parts]));

    private static Rule OnlyRule(RulesConfig config) => Assert.Single(Assert.Single(config.Folders).Rules);

    [Fact]
    public void RoundTrip_KeepsEverything()
    {
        var rule = new Rule(
            "Everything",
            new Condition.All([
                new Condition.Any([
                    new Condition.Name(new TextMatch { StartsWith = "Screen", Regex = "\\d" }),
                    new Condition.FileExtension(["png", "tar.gz"]),
                ]),
                new Condition.Not(new Condition.Kind(FileKind.Video)),
                new Condition.Size(new NumberMatch { GreaterThan = 1_000, LessThan = 2.5e9 }),
                new Condition.Added(new DateMatch { OlderThanDays = 7 }),
                new Condition.Created(new DateMatch { Before = "2025-01-01" }),
                new Condition.Modified(new DateMatch { After = "2024-01-01" }),
                new Condition.AgeDays(new NumberMatch { AtLeast = 30 }),
                new Condition.Tag(new TagMatch { Has = "Work", Lacks = "Keep" }),
                new Condition.Color(ColorLabel.Orange),
                new Condition.SourceUrl(new TextMatch { Contains = "github" }),
                new Condition.IsFolder(false),
            ]),
            [
                new RuleAction.Rename("{date:yyyy-MM-dd} {name}.{ext}", ConflictPolicy.Skip),
                new RuleAction.Move("~/Archive/{added.year}", false, ConflictPolicy.Overwrite),
                new RuleAction.Copy("/tmp/backup", true, ConflictPolicy.Rename),
                new RuleAction.AddTags(["Sorted"]),
                new RuleAction.RemoveTags(["Inbox"]),
                new RuleAction.SetColor(ColorLabel.Green),
                new RuleAction.Open(),
                new RuleAction.Shell("echo \"$TIDYUP_FILE\""),
                new RuleAction.Trash(),
            ],
            Enabled: false, Mode: RuleMode.Live, ContinueMatching: true, AllowOverwrite: true);
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", IncludeSubfolders: true, Rules: [rule])]);

        var decoded = RulesYaml.Decode(RulesYaml.Encode(config));

        Assert.Equal("~/Downloads", Assert.Single(decoded.Folders).Path);
        Assert.True(decoded.Folders[0].IncludeSubfolders);
        Assert.Equal(rule, OnlyRule(decoded));
    }

    [Fact]
    public void Decode_ReadsHandWrittenShorthand()
    {
        const string yaml = """
            version: 1
            folders:
              - path: ~/Desktop
                rules:
                  - name: Screenshots
                    when:
                      all:
                        - name: { starts_with: "Screenshot" }
                        - kind: image
                        - size: { lt: "20 MB" }
                        - tag: Work
                    do:
                      - move: "~/Pictures/Screenshots/{added.year}-{added.month}"
                      - set_color: 4
            """;

        var rule = OnlyRule(RulesYaml.Decode(yaml));

        Assert.Equal(RuleMode.Preview, rule.Mode);
        Assert.True(rule.Enabled);
        Assert.Equal(
            new Condition.All([
                new Condition.Name(new TextMatch { StartsWith = "Screenshot" }),
                new Condition.Kind(FileKind.Image),
                new Condition.Size(new NumberMatch { LessThan = 20_000_000 }),
                new Condition.Tag(new TagMatch { Has = "Work" }),
            ]),
            rule.Condition);
        Assert.Equal<RuleAction[]>(
            [
                new RuleAction.Move("~/Pictures/Screenshots/{added.year}-{added.month}", true, ConflictPolicy.Rename),
                new RuleAction.SetColor(ColorLabel.Blue),
            ],
            [.. rule.Actions]);
    }

    [Fact]
    public void Decode_RejectsUnknownKeys()
    {
        const string yaml = """
            folders:
              - path: /tmp
                rules:
                  - name: Bad
                    when: { colour: red }
                    do: [ { trash: true } ]
            """;

        Assert.ThrowsAny<Exception>(() => RulesYaml.Decode(yaml));
    }

    [Fact]
    public void TemplateId_SurvivesYaml()
    {
        var rule = new Rule("Screenshots", new Condition.All([]), [new RuleAction.Trash()], TemplateId: "screenshots");
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Desktop", Rules: [rule])]);

        var decoded = RulesYaml.Decode(RulesYaml.Encode(config));

        Assert.Equal("screenshots", OnlyRule(decoded).TemplateId);
    }

    [Fact]
    public void NewKeys_RoundTripThroughYaml()
    {
        var rule = new Rule(
            "All new",
            new Condition.All([
                new Condition.Duplicate(true),
                new Condition.Contents(new TextMatch { Regex = "inv\\d+" }),
                new Condition.Taken(new DateMatch { OlderThanDays = 365 }),
                new Condition.LastOpened(new DateMatch { OlderThanDays = 90 }),
                new Condition.IsEmpty(false),
                new Condition.Name(new TextMatch { Glob = "*.jpg" }),
            ]),
            [
                new RuleAction.Archive("", ConflictPolicy.Skip),
                new RuleAction.Archive("Zips", ConflictPolicy.Rename),
            ]);
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Exclude: ["*.part", "Keep*"], Rules: [rule])]);

        var decoded = RulesYaml.Decode(RulesYaml.Encode(config));

        Assert.Equal(rule, OnlyRule(decoded));
        Assert.Equal<string[]>(["*.part", "Keep*"], [.. decoded.Folders[0].Exclude]);
    }

    [Fact]
    public void NewActions_RoundTripThroughYaml()
    {
        var rule = new Rule(
            "All",
            new Condition.All([]),
            [
                new RuleAction.Extract("", ConflictPolicy.Rename),
                new RuleAction.Extract("~/Unpacked", ConflictPolicy.Skip),
                new RuleAction.MakeAlias("~/Desktop/Links"),
                new RuleAction.RunShortcut("Resize Images"),
                new RuleAction.Move("~/Out", true, ConflictPolicy.RenameExisting),
            ]);
        var config = new RulesConfig(Folders: [new WatchedFolder("~/x", Rules: [rule])]);

        var decoded = RulesYaml.Decode(RulesYaml.Encode(config));

        Assert.Equal(rule, OnlyRule(decoded));
    }

    [Fact]
    public void Decode_DefaultsMissingKeys()
    {
        var config = RulesYaml.Decode("folders:\n  - path: ~/x\n");

        Assert.Equal(1, config.Version);
        var folder = Assert.Single(config.Folders);
        Assert.True(folder.Enabled);
        Assert.False(folder.IncludeSubfolders);
        Assert.Empty(folder.Rules);
        Assert.Empty(RulesYaml.Decode("").Folders);
    }

    [Fact]
    public void Verbs_MatchTheFileFormat()
    {
        Assert.Equal("add_tags", new RuleAction.AddTags(["a"]).Verb);
        Assert.Equal("alias", new RuleAction.MakeAlias("x").Verb);
        Assert.Equal("shortcut", new RuleAction.RunShortcut("x").Verb);
        Assert.Equal(ConflictPolicy.Skip, new RuleAction.Extract("", ConflictPolicy.Skip).Conflict);
        Assert.Null(new RuleAction.Trash().Conflict);
    }

    [Fact]
    public void Rule_IdIsIgnoredByEquality()
    {
        var first = new Rule("A", new Condition.All([]), [new RuleAction.Trash()]);
        var second = first with { Id = Guid.NewGuid(), TemplateId = "x" };

        Assert.NotEqual(first, second);
        Assert.True(first.IsSameRule(second));
        Assert.Equal(first, first with { Id = Guid.NewGuid() });
    }

    public static TheoryData<string> ValidFixtures() =>
        new(Directory.GetFiles(FixtureRoot, "*.yaml").Select(Path.GetFileName).OfType<string>());

    [Theory]
    [MemberData(nameof(ValidFixtures))]
    public void EveryFixture_DecodesAndRoundTrips(string fileName)
    {
        var decoded = RulesYaml.Decode(ReadFixture(fileName));

        Assert.Equal(decoded, RulesYaml.Decode(RulesYaml.Encode(decoded)));
    }

    [Fact]
    public void QuotedBooleanWords_AreFolderNames()
    {
        var rule = RulesYaml.Decode(ReadFixture("action-archive-extract-quoted.yaml")).Folders[0].Rules[0];

        Assert.Equal("true", Assert.IsType<RuleAction.Archive>(rule.Actions[0]).Destination);
        Assert.Equal("yes", Assert.IsType<RuleAction.Extract>(rule.Actions[1]).Destination);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("Yes", true)]
    [InlineData("OFF", false)]
    [InlineData("y", null)]
    [InlineData("n", null)]
    [InlineData("tRuE", null)]
    public void PlainBooleanWords_MatchYams(string word, bool? expected)
    {
        var node = new YamlDotNet.RepresentationModel.YamlScalarNode(word) { Style = YamlDotNet.Core.ScalarStyle.Plain };

        Assert.Equal(expected, YamlValues.TryAsBool(node));
    }

    [Fact]
    public void Fixtures_AreFound()
    {
        Assert.True(ValidFixtures().Count > 15);
    }

    [Fact]
    public void MacFile_LoadsWithShortcutStepAndUnixPaths()
    {
        var decoded = RulesYaml.Decode(ReadFixture("mac-paths-and-shortcut.yaml"));
        var again = RulesYaml.Decode(RulesYaml.Encode(decoded));

        var folder = Assert.Single(again.Folders);
        Assert.Equal("/Users/x/Desktop", folder.Path);
        Assert.Contains(new RuleAction.RunShortcut("Resize Images"), folder.Rules[0].Actions);
        Assert.Equal("photos", folder.Rules[0].TemplateId);
    }

    [Fact]
    public void WindowsFile_KeepsBackslashPaths()
    {
        var again = RulesYaml.Decode(RulesYaml.Encode(RulesYaml.Decode(ReadFixture("windows-paths.yaml"))));

        Assert.Equal(@"C:\Users\x\Downloads", again.Folders[0].Path);
        Assert.Equal(
            new RuleAction.Move(@"C:\Users\x\Documents\Installers\{added.year}", true, ConflictPolicy.Rename),
            again.Folders[0].Rules[0].Actions[0]);
    }

    public static TheoryData<string, string> InvalidFixtures()
    {
        var data = new TheoryData<string, string>();
        foreach (var line in File.ReadAllLines(Path.Combine(FixtureRoot, "expected-errors.txt")).Where(l => l.Length > 0))
        {
            var parts = line.Split('\t');
            data.Add(parts[0], parts[1]);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidFixtures))]
    public void InvalidFixture_FailsWithTheExpectedMessage(string fileName, string expectedMessagePart)
    {
        var error = Assert.ThrowsAny<Exception>(() => RulesYaml.Decode(ReadFixture("invalid", fileName)));

        Assert.Contains(expectedMessagePart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Encode_QuotesTextThatLooksLikeOtherTypes()
    {
        var rule = new Rule("yes", new Condition.Name(new TextMatch { EqualsText = "123" }), [new RuleAction.AddTags(["true", "~", ""])]);
        var config = new RulesConfig(Folders: [new WatchedFolder("007", Rules: [rule])]);

        var decoded = RulesYaml.Decode(RulesYaml.Encode(config));

        Assert.Equal("007", decoded.Folders[0].Path);
        Assert.Equal(rule, OnlyRule(decoded));
    }

    [Fact]
    public void Encode_StartsWithTheSameHeaderAsTheMac()
    {
        var text = RulesYaml.Encode(new RulesConfig());

        Assert.StartsWith("# TidyUpMyFiles rules", text, StringComparison.Ordinal);
        Assert.DoesNotContain("...", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("10 MB", 10_000_000)]
    [InlineData("1.5 GB", 1_500_000_000)]
    [InlineData("512", 512)]
    [InlineData("2kb", 2_000)]
    [InlineData(" 3 B ", 3)]
    public void SizeParser_ReadsUnits(string text, double expected)
    {
        Assert.Equal(expected, SizeParser.Parse(text));
    }

    [Fact]
    public void SizeParser_RejectsWords()
    {
        Assert.Null(SizeParser.Parse("ten MB"));
    }

    [Theory]
    [InlineData("setup.exe", false, FileKind.Installer)]
    [InlineData("tool.MSI", false, FileKind.Installer)]
    [InlineData("tool.msix", false, FileKind.Installer)]
    [InlineData("app.appinstaller", false, FileKind.Installer)]
    [InlineData("disk.dmg", false, FileKind.Installer)]
    [InlineData("Report.PDF", false, FileKind.Pdf)]
    [InlineData("backup.tar.gz", false, FileKind.Archive)]
    [InlineData("notes", false, FileKind.Other)]
    [InlineData(".bashrc", false, FileKind.Other)]
    [InlineData("Photos", true, FileKind.Folder)]
    [InlineData("Book.pages", true, FileKind.Document)]
    public void FileKind_ClassifiesByExtension(string name, bool isDirectory, FileKind expected)
    {
        Assert.Equal(expected, FileKinds.Classify(name, isDirectory));
    }

    [Fact]
    public void WatchedFolder_ExcludesByNamePattern()
    {
        var folder = new WatchedFolder(@"C:\Downloads", Exclude: ["*.part", "Keep*", ""]);

        Assert.True(folder.IsExcluded(@"C:\Downloads\movie.PART"));
        Assert.True(folder.IsExcluded("/Users/x/Downloads/keep this.txt"));
        Assert.False(folder.IsExcluded(@"C:\Downloads\movie.mp4"));
    }
}

public class SettingsYamlTests
{
    [Fact]
    public void Decode_EmptyFileGivesDefaults()
    {
        var settings = SettingsYaml.Decode("");

        Assert.Equal(new AppSettings(), settings);
        Assert.False(settings.Paused);
        Assert.Equal(2, settings.StableSeconds);
        Assert.Equal(15, settings.RescanMinutes);
        Assert.True(settings.NotifyAfterBackgroundRuns);
        Assert.Equal(30, settings.SmartTrash.OlderThanDays);
        Assert.Equal(AIProviderKind.Ollama, settings.Ai.Provider);
        Assert.Equal("http://localhost:11434", settings.Ai.Endpoint);
        Assert.Equal("llama3.2", settings.Ai.Model);
    }

    [Fact]
    public void RoundTrip_KeepsEverything()
    {
        var settings = new AppSettings
        {
            Paused = true,
            AllowShellScripts = true,
            AllowShortcuts = true,
            StableSeconds = 3.5,
            RescanMinutes = 5,
            NotifyAfterBackgroundRuns = false,
            SmartTrash = new SmartTrashSettings { Enabled = true, OlderThanDays = 14, MaxSizeGB = 2.5, Confirmed = true },
            Ai = new AISettings
            {
                Enabled = true,
                Provider = AIProviderKind.OpenAI,
                Endpoint = "https://example.test/v1",
                Model = "m",
                AllowedFolders = ["~/Downloads"],
                ReadContentsFolders = ["~/Documents"],
            },
        };

        Assert.Equal(settings, SettingsYaml.Decode(SettingsYaml.Encode(settings)));
    }

    [Fact]
    public void Decode_UsesTheProvidersDefaultsWhenOnlyTheProviderIsGiven()
    {
        var settings = SettingsYaml.Decode("ai:\n  provider: anthropic\n");

        Assert.Equal(AIProviderKind.Anthropic, settings.Ai.Provider);
        Assert.Equal("https://api.anthropic.com", settings.Ai.Endpoint);
        Assert.Equal("claude-haiku-5-5", settings.Ai.Model);
    }

    [Fact]
    public void Encode_UsesTheMacKeys()
    {
        var text = SettingsYaml.Encode(new AppSettings());

        foreach (var key in new[] { "paused:", "allow_shell_scripts:", "allow_shortcuts:", "stable_seconds:", "rescan_minutes:",
                     "notify_after_background_runs:", "smart_trash:", "older_than_days:", "ai:", "provider: ollama",
                     "allowed_folders:", "read_contents_folders:" })
        {
            Assert.Contains(key, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Decode_RejectsAnUnknownProvider()
    {
        var error = Assert.ThrowsAny<Exception>(() => SettingsYaml.Decode("ai:\n  provider: bogus\n"));

        Assert.Contains("invalid String value", error.Message, StringComparison.Ordinal);
    }
}
