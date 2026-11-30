using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

public class RuleEngineTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_767_225_600); // 2026-01-01 00:00 UTC
    private static readonly RuleEngine Engine = new(Now, TimeZoneInfo.Utc);
    private const string Inbox = @"C:\tmp\inbox";

    private static FileFacts Facts(string name, long size = 1_000, double addedDaysAgo = 0, bool isDirectory = false,
        string[]? tags = null, ColorLabel color = ColorLabel.None, string[]? sources = null)
    {
        var added = Now.AddSeconds(-addedDaysAgo * 86_400);
        return new FileFacts(Path.Combine(Inbox, name))
        {
            IsDirectory = isDirectory,
            Size = size,
            Created = added,
            Modified = added,
            Added = added,
            Tags = new(tags ?? []),
            ColorLabel = color,
            SourceUrls = new(sources ?? []),
        };
    }

    private static Rule NewRule(string name, Condition condition, RuleAction[] actions,
        bool enabled = true, bool continueMatching = false) =>
        new(name, condition, actions, enabled, RuleMode.Preview, continueMatching);

    [Fact]
    public void NameMatches_AreCaseInsensitiveByDefault()
    {
        var file = Facts("Screenshot 2026-01-01 at 10.00.png");
        Assert.True(Engine.Evaluate(new Condition.Name(new() { StartsWith = "screenshot" }), file));
        Assert.True(Engine.Evaluate(new Condition.Name(new() { Contains = "AT 10" }), file));
        Assert.True(Engine.Evaluate(new Condition.Name(new() { EndsWith = ".PNG" }), file));
        Assert.False(Engine.Evaluate(new Condition.Name(new() { StartsWith = "screenshot", CaseSensitive = true }), file));
        Assert.True(Engine.Evaluate(new Condition.Name(new() { Regex = @"^screenshot \d{4}" }), file));
        Assert.False(Engine.Evaluate(new Condition.Name(new() { Regex = "[" }), file), "invalid regex never matches");
    }

    [Fact]
    public void Extension_HandlesCompoundAndDots()
    {
        Assert.True(Engine.Evaluate(new Condition.FileExtension(["tar.gz"]), Facts("backup.tar.gz")));
        Assert.True(Engine.Evaluate(new Condition.FileExtension([".DMG", "pkg"]), Facts("Setup.dmg")));
        Assert.False(Engine.Evaluate(new Condition.FileExtension(["dmg"]), Facts("notdmg")));
    }

    [Fact]
    public void Kinds()
    {
        Assert.Equal(FileKind.Image, Facts("a.HEIC").Kind);
        Assert.Equal(FileKind.Pdf, Facts("a.pdf").Kind);
        Assert.Equal(FileKind.Archive, Facts("a.tar.gz").Kind);
        Assert.Equal(FileKind.Installer, Facts("a.pkg").Kind);
        Assert.Equal(FileKind.Document, Facts("a.docx").Kind);
        Assert.Equal(FileKind.Spreadsheet, Facts("budget.xlsx").Kind);
        Assert.Equal(FileKind.Presentation, Facts("deck.key").Kind);
        Assert.Equal(FileKind.Code, Facts("data.json").Kind);
        Assert.Equal(FileKind.Ebook, Facts("novel.epub").Kind);
        Assert.Equal(FileKind.Font, Facts("Inter.otf").Kind);
        Assert.Equal(FileKind.Video, Facts("a.mov").Kind);
        Assert.Equal(FileKind.Audio, Facts("a.flac").Kind);
        Assert.Equal(FileKind.Folder, Facts("Stuff", isDirectory: true).Kind);
        Assert.Equal(FileKind.Other, Facts("unknown.xyz").Kind);
    }

    [Fact]
    public void SizeAgeAndDates()
    {
        var big = Facts("movie.mov", size: 50_000_000, addedDaysAgo: 10);
        Assert.True(Engine.Evaluate(new Condition.Size(new() { GreaterThan = 10_000_000 }), big));
        Assert.False(Engine.Evaluate(new Condition.Size(new() { LessThan = 10_000_000 }), big));
        Assert.True(Engine.Evaluate(new Condition.AgeDays(new() { GreaterThan = 7 }), big));
        Assert.False(Engine.Evaluate(new Condition.AgeDays(new() { GreaterThan = 30 }), big));
        Assert.True(Engine.Evaluate(new Condition.Added(new() { OlderThanDays = 7 }), big));
        Assert.True(Engine.Evaluate(new Condition.Created(new() { Before = "2025-12-31" }), big));
        Assert.False(Engine.Evaluate(new Condition.Modified(new() { After = "2025-12-31" }), big));
        Assert.True(Engine.Evaluate(new Condition.Modified(new() { NewerThanDays = 11 }), big));
    }

    [Fact]
    public void TagsColorSourceAndFolder()
    {
        var file = Facts("x.zip", tags: ["Work"], color: ColorLabel.Red, sources: ["https://github.com/a/b.zip"]);
        Assert.True(Engine.Evaluate(new Condition.Tag(new() { Has = "work" }), file));
        Assert.False(Engine.Evaluate(new Condition.Tag(new() { Lacks = "Work" }), file));
        Assert.True(Engine.Evaluate(new Condition.Color(ColorLabel.Red), file));
        Assert.True(Engine.Evaluate(new Condition.SourceUrl(new() { Contains = "github.com" }), file));
        Assert.False(Engine.Evaluate(new Condition.IsFolder(true), file));
    }

    [Fact]
    public void NestedAndOrNot()
    {
        // (image OR pdf) AND NOT name contains "keep"
        var condition = new Condition.All([
            new Condition.Any([new Condition.Kind(FileKind.Image), new Condition.Kind(FileKind.Pdf)]),
            new Condition.Not(new Condition.Name(new() { Contains = "keep" })),
        ]);
        Assert.True(Engine.Evaluate(condition, Facts("photo.jpg")));
        Assert.True(Engine.Evaluate(condition, Facts("report.pdf")));
        Assert.False(Engine.Evaluate(condition, Facts("keep-photo.jpg")));
        Assert.False(Engine.Evaluate(condition, Facts("song.mp3")));
        Assert.True(Engine.Evaluate(new Condition.All([]), Facts("anything")), "empty AND matches everything");
        Assert.False(Engine.Evaluate(new Condition.Any([]), Facts("anything")), "empty OR matches nothing");
    }

    [Fact]
    public void FirstMatch_StopsUnlessContinueMatching()
    {
        var tagRule = NewRule("Tag", new Condition.Kind(FileKind.Image), [new RuleAction.AddTags(["Seen"])], continueMatching: true);
        var imageRule = NewRule("Images", new Condition.Kind(FileKind.Image),
            [new RuleAction.Move("~/Pictures", true, ConflictPolicy.Rename)]);
        var laterRule = NewRule("Later", new Condition.Kind(FileKind.Image), [new RuleAction.Trash()]);
        var disabled = NewRule("Off", new Condition.Kind(FileKind.Image), [new RuleAction.Trash()], enabled: false);

        var matched = Engine.MatchingRules([disabled, tagRule, imageRule, laterRule], Facts("a.png"));
        Assert.Equal(["Tag", "Images"], matched.Select(rule => rule.Name));
    }

    [Fact]
    public void Plan_ResolvesRelativeFoldersAndChainsActions()
    {
        var rule = NewRule("Chain", new Condition.Kind(FileKind.Pdf), [
            new RuleAction.Rename("{added:yyyy-MM-dd} {name}.{ext}", ConflictPolicy.Rename),
            new RuleAction.Move("PDF/{added.year}", true, ConflictPolicy.Rename),
        ]);
        var steps = Engine.Plan(rule, Facts("invoice.pdf", addedDaysAgo: 1));
        Assert.Equal(2, steps.Count);
        Assert.Equal(@"C:\tmp\inbox\2025-12-31 invoice.pdf", steps[0].Target);
        Assert.Equal(@"C:\tmp\inbox\2025-12-31 invoice.pdf", steps[1].Source);
        Assert.Equal(@"C:\tmp\inbox\PDF\2025\2025-12-31 invoice.pdf", steps[1].Target);
    }

    [Fact]
    public void Plan_StopsAfterTrash()
    {
        var rule = NewRule("Bin", new Condition.All([]), [new RuleAction.Trash(), new RuleAction.Open()]);
        Assert.Equal([new RuleAction.Trash()], Engine.Plan(rule, Facts("old.dmg")).Select(step => step.Action));
    }

    [Fact]
    public void Plan_KeepsEveryStepForTagAndColorActions()
    {
        var rule = NewRule("Tags", new Condition.All([]), [
            new RuleAction.AddTags(["b", "a"]),
            new RuleAction.RemoveTags(["B"]),
            new RuleAction.SetColor(ColorLabel.Green),
        ]);
        Assert.Equal(3, Engine.Plan(rule, Facts("x.txt", tags: ["c"])).Count);
    }

    [Fact]
    public void Matches_FollowsAMoveForTheNextRule()
    {
        var first = NewRule("Move", new Condition.Kind(FileKind.Pdf),
            [new RuleAction.Move(@"C:\Archive", true, ConflictPolicy.Rename)], continueMatching: true);
        var second = NewRule("Rename", new Condition.All([]),
            [new RuleAction.Rename("x {name}.{ext}", ConflictPolicy.Rename)]);

        var result = Engine.Matches([first, second], Facts("a.pdf"));

        Assert.Equal(["Move", "Rename"], result.Select(match => match.Rule.Name));
        Assert.Equal(@"C:\Archive\a.pdf", result[1].Steps[0].Source);
        Assert.Equal(@"C:\Archive\x a.pdf", result[1].Steps[0].Target);
    }

    [Fact]
    public void Matches_StopsAfterATrashRule()
    {
        var bin = NewRule("Bin", new Condition.All([]), [new RuleAction.Trash()], continueMatching: true);
        var after = NewRule("After", new Condition.All([]), [new RuleAction.Open()]);
        Assert.Equal(["Bin"], Engine.Matches([bin, after], Facts("a.pdf")).Select(match => match.Rule.Name));
    }

    [Fact]
    public void Step_TargetsPerAction()
    {
        var file = Facts("Backup.tar.gz");
        Assert.Equal(@"C:\tmp\inbox\Backup.tar.gz.zip", Engine.Step(new RuleAction.Archive("", ConflictPolicy.Rename), file).Target);
        Assert.Equal(@"C:\tmp\inbox\Backup", Engine.Step(new RuleAction.Extract("", ConflictPolicy.Rename), file).Target);
        Assert.Equal(@"C:\Links\Backup.tar.gz alias.lnk", Engine.Step(new RuleAction.MakeAlias(@"C:\Links"), file).Target);
        Assert.Null(Engine.Step(new RuleAction.Trash(), file).Target);
    }

    [Fact]
    public void Step_UsesTheCounter()
    {
        var step = Engine.Step(new RuleAction.Rename("{name} {counter}.{ext}", ConflictPolicy.Rename), Facts("a.txt"), counter: 4);
        Assert.Equal(@"C:\tmp\inbox\a 4.txt", step.Target);
    }

    [Theory]
    [InlineData("backup.tar.gz", "backup")]
    [InlineData("A.TGZ", "A")]
    [InlineData("data.zip", "data")]
    [InlineData(".zip", ".zip")]
    [InlineData("notes.txt", "notes")]
    [InlineData(".env", ".env")]
    public void ArchiveBaseName_DropsArchiveExtensions(string fileName, string expected) =>
        Assert.Equal(expected, RuleEngine.ArchiveBaseName(fileName));

    [Fact]
    public void Abbreviate_ShortensTheHomeFolder()
    {
        var home = PathTools.HomeDirectory;
        Assert.Equal("~", RuleEngine.Abbreviate(home));
        Assert.Equal(@"~\Pictures", RuleEngine.Abbreviate(Path.Combine(home, "Pictures")));
        Assert.Equal(@"C:\Elsewhere\x", RuleEngine.Abbreviate(@"C:\Elsewhere\x"));
        Assert.Equal(home + "x", RuleEngine.Abbreviate(home + "x"));
    }

    [Fact]
    public void Summary_DescribesEachStep()
    {
        var file = Facts("a.txt");
        Assert.Equal("Rename to b.txt", new PlannedStep(new RuleAction.Rename("b", ConflictPolicy.Rename), file.Path, @"C:\tmp\inbox\b.txt").Summary);
        Assert.Equal("Add tags a, b", new PlannedStep(new RuleAction.AddTags(["a", "b"]), file.Path, null).Summary);
        Assert.Equal("Set color label Red", new PlannedStep(new RuleAction.SetColor(ColorLabel.Red), file.Path, null).Summary);
        Assert.Equal("Move to the Recycle Bin", new PlannedStep(new RuleAction.Trash(), file.Path, null).Summary);
        Assert.Equal("Run Shortcut \u201CX\u201D", new PlannedStep(new RuleAction.RunShortcut("X"), file.Path, null).Summary);
    }

    [Fact]
    public void TextMatch_GlobHonoursCaseSensitivity()
    {
        Assert.True(new TextMatch { Glob = "invoice-*.pdf" }.Matches("Invoice-7.PDF"));
        Assert.False(new TextMatch { Glob = "invoice-*.pdf", CaseSensitive = true }.Matches("Invoice-7.pdf"));
        Assert.True(new TextMatch { Glob = "Invoice-?.pdf", CaseSensitive = true }.Matches("Invoice-7.pdf"));
        Assert.False(new TextMatch { Glob = "*.png", Contains = "zzz" }.Matches("a.png"), "every set field must hold");
    }

    [Fact]
    public void TextMatch_SlowRegexCountsAsNoMatch()
    {
        var match = new TextMatch { Regex = "^(a+)+$" };
        Assert.False(match.Matches(new string('a', 60) + "!"));
    }

    [Fact]
    public void DateMatch_ReadsDaysInTheGivenTimeZone()
    {
        var plusNine = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(9), "test", "test");
        var date = new DateTimeOffset(2025, 12, 31, 20, 0, 0, TimeSpan.Zero); // 2026-01-01 05:00 at +9
        Assert.True(new DateMatch { After = "2025-12-31" }.Matches(date, Now, plusNine));
        Assert.False(new DateMatch { After = "2025-12-31" }.Matches(date, Now, TimeZoneInfo.Utc));
        Assert.False(new DateMatch { Before = "2025-12-31" }.Matches(null, Now, TimeZoneInfo.Utc), "no date never matches");
        Assert.False(new DateMatch { Before = "nonsense" }.Matches(date, Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Missing_DatesNeverMatchAgeConditions()
    {
        var file = new FileFacts(Path.Combine(Inbox, "x.txt"));
        Assert.False(Engine.Evaluate(new Condition.AgeDays(new() { GreaterThan = 0 }), file));
        Assert.False(Engine.Evaluate(new Condition.LastOpened(new() { OlderThanDays = 0 }), file));
    }

    [Fact]
    public void ContentsDuplicateAndEmpty()
    {
        var file = Facts("x.txt") with { TextContent = "Invoice total", DuplicateOf = @"C:\tmp\inbox\y.txt", IsEmpty = true };
        Assert.True(Engine.Evaluate(new Condition.Contents(new() { Contains = "total" }), file));
        Assert.False(Engine.Evaluate(new Condition.Contents(new() { Contains = "total" }), Facts("y.txt")));
        Assert.True(Engine.Evaluate(new Condition.Duplicate(true), file));
        Assert.True(Engine.Evaluate(new Condition.IsEmpty(true), file));
    }

    [Fact]
    public void Taken_FallsBackToCreated()
    {
        var file = Facts("x.jpg", addedDaysAgo: 40);
        Assert.True(Engine.Evaluate(new Condition.Taken(new() { OlderThanDays = 30 }), file));
        Assert.False(Engine.Evaluate(new Condition.Taken(new() { OlderThanDays = 30 }), file with { Taken = Now }));
    }
}
