using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Template tests expect a known screenshot folder, whatever this machine is set to.</summary>
internal sealed class PinnedScreenshotFolder : IDisposable
{
    public const string Variable = "TIDYUP_SCREENSHOT_FOLDER";

    private readonly string? previous = Environment.GetEnvironmentVariable(Variable);

    public PinnedScreenshotFolder(string folder = "~/Desktop") => Environment.SetEnvironmentVariable(Variable, folder);

    public void Dispose() => Environment.SetEnvironmentVariable(Variable, previous);
}

/// <summary>Ports TemplateTests.swift.</summary>
[Collection("Environment")]
public sealed class TemplateTests : IDisposable
{
    private readonly PinnedScreenshotFolder pin = new();

    public void Dispose() => pin.Dispose();

    private static Template Find(string id) => Templates.All.First(template => template.Id == id);

    private static Template Screenshots => Find("screenshots");

    [Fact]
    public void AddingATemplateTwiceAddsItOnce()
    {
        var (first, addedFirst) = Templates.Install(Screenshots, new RulesConfig());
        var (second, addedSecond) = Templates.Install(Screenshots, first);
        var (third, addedThird) = Templates.Install(Screenshots, second);

        Assert.True(addedFirst);
        Assert.False(addedSecond);
        Assert.False(addedThird);
        Assert.Single(third.Folders.SelectMany(folder => folder.Rules));
        Assert.True(Templates.IsInstalled(Screenshots, third));
    }

    [Fact]
    public void OlderCopiesWithoutTemplateIdStillCount()
    {
        var rule = Screenshots.Rule with { TemplateId = null };
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Desktop", Rules: [rule])]);

        Assert.True(Templates.IsInstalled(Screenshots, config));
        Assert.False(Templates.Install(Screenshots, config).Added);
    }

    [Fact]
    public void RecommendedSetInstallsEverythingOnceWithCatchAllLast()
    {
        var (config, added) = Templates.InstallRecommended(new RulesConfig());
        Assert.Equal(Templates.All.Count, added);
        Assert.Equal(0, Templates.InstallRecommended(config).Added);
        var downloads = config.Folders.First(folder => folder.Path == @"~\Downloads");
        Assert.Equal("old-downloads", downloads.Rules[^1].TemplateId);
        Assert.All(config.Folders.SelectMany(folder => folder.Rules), rule => Assert.Equal(RuleMode.Preview, rule.Mode));

        Assert.Equal(Templates.All.Count, Templates.RecommendedInPreview(config));
        var live = Templates.MakeRecommendedLive(config);
        Assert.Equal(Templates.All.Count, live.Changed);
        Assert.Equal(0, Templates.RecommendedInPreview(live.Config));
    }

    [Fact]
    public void DuplicateRulesAreCleanedUp_RepeatedFoldersAreKept()
    {
        var copy = Screenshots.Rule with { TemplateId = null };
        var custom = new Rule("Mine", new Condition.Kind(FileKind.Pdf), [new RuleAction.Trash()]);
        var config = new RulesConfig(Folders:
        [
            new WatchedFolder("~/Desktop", Rules: [Screenshots.Rule, Screenshots.Rule, copy, custom]),
            new WatchedFolder("~/Desktop", Rules: [Screenshots.Rule, custom]),
        ]);

        var cleaned = config.RemoveDuplicateRules();

        Assert.Equal(2, cleaned.Removed);
        Assert.Equal(2, cleaned.Config.Folders.Count);
        Assert.Equal(["Screenshots", "Mine"], cleaned.Config.Folders[0].Rules.Select(rule => rule.Name));
        Assert.Equal(["Screenshots", "Mine"], cleaned.Config.Folders[1].Rules.Select(rule => rule.Name));
        Assert.Equal([PathTools.ForDisplay(@"~\Desktop")], cleaned.Config.RepeatedFolders());
    }

    [Fact]
    public void TemplateIdSurvivesYaml()
    {
        var config = Templates.Install(Screenshots, new RulesConfig()).Config;

        var decoded = RulesYaml.Decode(RulesYaml.Encode(config));

        Assert.Equal("screenshots", decoded.Folders[0].Rules[0].TemplateId);
    }

    [Fact]
    public void TemplateIdsAreTheSharedOnes()
    {
        Assert.Equal(
            ["duplicates", "screenshots", "old-installers", "images", "pdf", "documents", "spreadsheets", "presentations",
             "videos", "audio", "code", "ebooks", "fonts", "archives", "old-downloads"],
            Templates.All.Select(template => template.Id));
    }

    [Fact]
    public void OldInstallersAlsoCatchesWindowsInstallers()
    {
        var rule = Find("old-installers").Rule;

        Assert.Equal(
            new Condition.All([new Condition.FileExtension(["dmg", "pkg", "exe", "msi", "msix"]),
                               new Condition.AgeDays(new NumberMatch { GreaterThan = 7 })]),
            rule.Condition);
    }

    [Fact]
    public void ScreenshotRuleMatchesTheWindowsFileName()
    {
        var condition = Assert.IsType<Condition.All>(Screenshots.Rule.Condition);
        var names = Assert.IsType<Condition.Any>(condition.Items[0]);

        var matchesWindowsName = names.Items.OfType<Condition.Name>()
            .Any(name => name.Match.Matches("Screenshot 2026-11-30 130501.png"));
        Assert.True(matchesWindowsName);
    }

    [Fact]
    public void ScreenshotTemplateFollowsTheConfiguredFolder()
    {
        using var other = new PinnedScreenshotFolder("~/Documents");
        var template = Screenshots;
        Assert.Equal("~/Documents", template.FolderPath);

        // Someone who added it for the Desktop earlier is offered it again for the real location.
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Desktop", Rules: [template.Rule]), new WatchedFolder("~/Documents")]);
        Assert.False(Templates.IsInstalled(template, config));
        var (installed, added) = Templates.Install(template, config);
        Assert.True(added);
        Assert.Equal("screenshots", installed.Folders.First(folder => folder.Path == "~/Documents").Rules[0].TemplateId);
    }

    [Fact]
    public void ScreenshotDefaultFolderIsPicturesScreenshotsOnWindows()
    {
        Environment.SetEnvironmentVariable(PinnedScreenshotFolder.Variable, null);

        Assert.Equal(@"~\Pictures\Screenshots", ScreenshotLocation.FolderPath);
    }

    [Fact]
    public void TemplatesCanBeAddedToAnyFolderOncePerFolder()
    {
        var images = Find("images");
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Documents")]);

        config = Templates.Install(images, config).Config; // its own folder (~/Downloads)
        Assert.False(Templates.IsInstalled(images, config, "~/Documents"));
        var added = Templates.Install(images, config, "~/Documents");
        Assert.True(added.Added);
        var again = Templates.Install(images, added.Config, "~/Documents");
        Assert.False(again.Added);
        Assert.Equal(["Images"], again.Config.Folders.First(folder => folder.Path == "~/Documents").Rules.Select(rule => rule.Name));
    }

    [Fact]
    public void NewRulesSlotIntoPriorityOrderForExistingSetups()
    {
        var config = new RulesConfig();
        foreach (var id in new[] { "images", "old-downloads" })
        {
            config = Templates.Install(Find(id), config).Config;
        }

        config = Templates.InstallRecommended(config).Config;

        var ids = config.Folders.First(folder => folder.Path == @"~\Downloads").Rules.Select(rule => rule.TemplateId);
        Assert.Equal(Templates.All.Where(template => template.FolderPath == @"~\Downloads").Select(template => template.Id), ids);
    }

    [Fact]
    public void UntouchedOldDownloadsRuleIsUpgradedButEditedOnesAreNot()
    {
        RuleAction[] oldActions = [new RuleAction.Move("~/Archive/Downloads/{added.year}", true, ConflictPolicy.Rename)];
        var untouched = new Rule("Old downloads",
            new Condition.All([new Condition.IsFolder(false), new Condition.AgeDays(new NumberMatch { GreaterThan = 30 })]),
            oldActions, Mode: RuleMode.Live, TemplateId: "old-downloads");
        var edited = untouched with
        {
            Actions = new RuleAction[] { new RuleAction.Move("~/Somewhere/Mine", true, ConflictPolicy.Rename) },
        };
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Rules: [untouched]),
                                               new WatchedFolder("~/Desktop", Rules: [edited])]);

        var first = Templates.UpgradeUntouched(config);

        Assert.Single(first.Upgraded);
        Assert.Equal(
            [new RuleAction.Move(@"~\Archive\Downloads\{added.year}-{added.month}", true, ConflictPolicy.Rename)],
            first.Config.Folders[0].Rules[0].Actions);
        Assert.Equal(RuleMode.Live, first.Config.Folders[0].Rules[0].Mode);
        Assert.Equal(edited.Actions, first.Config.Folders[1].Rules[0].Actions);
        Assert.Empty(Templates.UpgradeUntouched(first.Config).Upgraded);
    }

    private static readonly Condition OldInstallerCondition =
        new Condition.All([new Condition.FileExtension(["dmg", "pkg"]), new Condition.AgeDays(new NumberMatch { GreaterThan = 7 })]);

    [Fact]
    public void OldTwoExtensionInstallerRuleWithoutTemplateIdIsAdoptedNotDuplicated()
    {
        var installers = Find("old-installers");
        var legacy = new Rule("Old installers", OldInstallerCondition, [new RuleAction.Trash()]);
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Rules: [legacy])]);

        Assert.True(Templates.IsInstalled(installers, config));
        Assert.False(Templates.Install(installers, config).Added);
        var adopted = Templates.AdoptLegacyRules(config);
        Assert.Equal(1, adopted.Adopted);
        Assert.Equal("old-installers", adopted.Config.Folders[0].Rules[0].TemplateId);
        var upgraded = Templates.UpgradeUntouched(adopted.Config);
        Assert.Equal(["Old installers"], upgraded.Upgraded);
        Assert.Equal(installers.Rule.Condition, upgraded.Config.Folders[0].Rules[0].Condition);
        Assert.Single(upgraded.Config.Folders.SelectMany(folder => folder.Rules));
    }

    [Fact]
    public void TaggedOldInstallerRuleIsUpgradedToTheWindowsInstallerList()
    {
        var tagged = new Rule("Old installers", OldInstallerCondition, [new RuleAction.Trash()],
            Mode: RuleMode.Live, TemplateId: "old-installers");
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Rules: [tagged])]);

        var upgraded = Templates.UpgradeUntouched(config);

        Assert.Equal(["Old installers"], upgraded.Upgraded);
        Assert.Equal(
            new Condition.All([new Condition.FileExtension(["dmg", "pkg", "exe", "msi", "msix"]),
                               new Condition.AgeDays(new NumberMatch { GreaterThan = 7 })]),
            upgraded.Config.Folders[0].Rules[0].Condition);
        Assert.Equal(RuleMode.Live, upgraded.Config.Folders[0].Rules[0].Mode);
    }

    [Fact]
    public void CardTexts_ShowRealFoldersAndWindowsWords()
    {
        foreach (var template in Templates.All)
        {
            Assert.DoesNotContain("~", template.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Trash", template.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Finder", template.Detail, StringComparison.Ordinal);
        }

        Assert.Contains("Recycle Bin", Find("duplicates").Detail, StringComparison.Ordinal);
        Assert.Contains(PathTools.ForDisplay(@"~\Pictures\Screenshots"), Screenshots.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void VideosGoToTheWindowsVideosFolder()
    {
        var videos = Find("videos");

        Assert.Equal([new RuleAction.Move(@"~\Videos\Downloads", true, ConflictPolicy.Rename)], videos.Rule.Actions);
        Assert.Contains(PathTools.ForDisplay(@"~\Videos\Downloads"), videos.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("~", videos.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void VideosRuleFromTheMacIsRecognisedAndUpgraded()
    {
        var videos = Find("videos");
        RuleAction[] macActions = [new RuleAction.Move("~/Movies/Downloads", true, ConflictPolicy.Rename)];
        var untagged = videos.Rule with { TemplateId = null, Actions = macActions };
        var tagged = videos.Rule with { Actions = macActions, Mode = RuleMode.Live };
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Rules: [untagged]),
                                               new WatchedFolder("~/Other", Rules: [tagged])]);

        Assert.True(Templates.IsInstalled(videos, config));
        Assert.Equal(1, Templates.AdoptLegacyRules(config).Adopted);
        var upgraded = Templates.UpgradeUntouched(config);
        Assert.Equal(["Videos"], upgraded.Upgraded);
        Assert.Equal(videos.Rule.Actions, upgraded.Config.Folders[1].Rules[0].Actions);
        Assert.Equal(RuleMode.Live, upgraded.Config.Folders[1].Rules[0].Mode);
    }

    [Fact]
    public void RulesFromBeforeTemplateIdsAreRecognisedAndTurnedOn()
    {
        var legacy = Find("old-installers").Rule with { TemplateId = null };
        var custom = new Rule("Old installers", new Condition.Kind(FileKind.Installer), [new RuleAction.Trash()]);
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Rules: [legacy]),
                                               new WatchedFolder("~/Elsewhere", Rules: [custom])]);

        Assert.Equal(0, Templates.RecommendedInPreview(config));
        var adopted = Templates.AdoptLegacyRules(config);
        Assert.Equal(1, adopted.Adopted);
        Assert.Equal("old-installers", adopted.Config.Folders[0].Rules[0].TemplateId);
        Assert.Null(adopted.Config.Folders[1].Rules[0].TemplateId);
        Assert.Equal(1, Templates.RecommendedInPreview(adopted.Config));
        var live = Templates.MakeRecommendedLive(adopted.Config);
        Assert.Equal(1, live.Changed);
        Assert.Equal(RuleMode.Live, live.Config.Folders[0].Rules[0].Mode);
    }
}

/// <summary>The recommended Downloads rules applied to a sandbox: each kind of file goes somewhere meaningful.</summary>
[Collection("Environment")]
public sealed class RecommendedRoutingTests : SandboxTest
{
    private static readonly string[] SampleFiles =
    [
        "budget.xlsx", "letter.docx", "deck.pptx", "config.json", "clip.mp4", "song.mp3",
        "novel.epub", "Inter.otf", "photo.jpg", "manual.pdf", "mystery.xyz",
    ];

    [Fact]
    public void EachKindHasItsOwnHome()
    {
        using var pin = new PinnedScreenshotFolder();
        DemoHome.Run(Root, () =>
        {
            var config = Templates.InstallRecommended(new RulesConfig()).Config;
            var downloads = config.Folders.First(folder => folder.Path == @"~\Downloads");
            Assert.Equal("duplicates", downloads.Rules[0].TemplateId);
            Assert.Equal("old-downloads", downloads.Rules[^1].TemplateId);

            foreach (var name in SampleFiles)
            {
                MakeFile(name, contents: $"content of {name}");
            }

            var folder = new WatchedFolder(Inbox, Rules: downloads.Rules);
            var organizer = new Organizer(new RulesConfig(Folders: [folder]), new AppSettings(), Store, Trash, new NoOpener(), Guard);
            var previews = organizer.Simulate(folder);

            string? Destination(string name)
            {
                var target = previews.FirstOrDefault(item => Path.GetFileName(item.File) == name)?.Steps[^1].Target;
                return target is null ? null : Path.GetDirectoryName(target);
            }

            string Home(string relative) => Path.Combine(Root, relative);

            Assert.Equal(Home(@"Documents\Spreadsheets"), Destination("budget.xlsx"));
            Assert.Equal(Home(@"Documents\Docs"), Destination("letter.docx"));
            Assert.Equal(Home(@"Documents\Presentations"), Destination("deck.pptx"));
            Assert.Equal(Home(@"Documents\Code & Data"), Destination("config.json"));
            Assert.Equal(Home(@"Videos\Downloads"), Destination("clip.mp4"));
            Assert.Equal(Home(@"Music\Downloads"), Destination("song.mp3"));
            Assert.Equal(Home(@"Documents\Books"), Destination("novel.epub"));
            Assert.Equal(Home(@"Documents\Fonts"), Destination("Inter.otf"));
            Assert.Equal(Home(@"Pictures\Downloads"), Destination("photo.jpg"));
            Assert.Equal(Home(@"Documents\PDF"), Destination("manual.pdf"));
            Assert.Null(Destination("mystery.xyz"));
        });
    }
}

public sealed class BatchTemplateTests
{
    private const string Folder = @"~\Scans";

    private static Template Find(string id) => Templates.All.First(template => template.Id == id);

    [Fact]
    public void InstallMany_AddsEachOnceInCatalogOrder()
    {
        var config = Templates.Install(Find("pdf"), new RulesConfig(Folders: [new WatchedFolder(Folder)]), Folder).Config;

        var (updated, added) = Templates.InstallMany([Find("documents"), Find("pdf"), Find("images")], config, Folder);

        Assert.Equal(2, added);
        var expected = Templates.All.Select(template => template.Id).Where(id => id is "images" or "pdf" or "documents");
        Assert.Equal(expected, updated.Folders.Single().Rules.Select(rule => rule.TemplateId));
    }

    [Fact]
    public void InstallMany_NothingNew_ReturnsZeroAndSameConfig()
    {
        var first = Templates.InstallMany([Find("images"), Find("pdf")], new RulesConfig(Folders: [new WatchedFolder(Folder)]), Folder).Config;

        var (again, added) = Templates.InstallMany([Find("images"), Find("pdf")], first, Folder);

        Assert.Equal(0, added);
        Assert.Equal(first, again);
    }

    [Fact]
    public void WithPreviewRulesLive_ChangesOnlyEnabledPreviewRules()
    {
        var condition = new Condition.FileExtension(["pdf"]);
        var previewOn = new Rule("On", condition, [new RuleAction.Trash()]);
        var previewOff = new Rule("Off", condition, [new RuleAction.Trash()], Enabled: false);
        var live = new Rule("Live", condition, [new RuleAction.Trash()], Mode: RuleMode.Live);
        var folder = new WatchedFolder(Folder, Rules: [previewOn, previewOff, live]);

        Assert.Equal(1, folder.PreviewRuleCount);
        var updated = folder.WithPreviewRulesLive();

        Assert.Equal(folder.Id, updated.Id);
        Assert.Equal([previewOn with { Mode = RuleMode.Live }, previewOff, live], updated.Rules);
        Assert.Equal(0, updated.PreviewRuleCount);
    }
}

[Collection("Environment")]
public sealed class CardTextTests : IDisposable
{
    private readonly PinnedScreenshotFolder pin = new();

    public void Dispose() => pin.Dispose();

    private static Template Find(string id) => Templates.All.First(template => template.Id == id);

    private static string Home(string relative) => Path.Combine(PathTools.HomeDirectory, relative);

    [Fact]
    public void WithoutHome_ShortensOnlyPathsInsideTheHomeFolder()
    {
        Assert.Equal(@"PDFs → Documents\PDF", PathTools.WithoutHome($@"PDFs → {Home(@"Documents\PDF")}"));
        Assert.Equal(@"Photos → D:\Photos", PathTools.WithoutHome(@"Photos → D:\Photos"));
        Assert.Equal($@"{PathTools.HomeDirectory}Other\x", PathTools.WithoutHome($@"{PathTools.HomeDirectory}Other\x"));
    }

    [Fact]
    public void FolderPageDetail_LeavesOutTheFolderTheRuleIsIn()
    {
        Assert.Equal(@"PDFs → Documents\PDF", Templates.FolderPageDetail(Find("pdf")));
        Assert.Equal("Exact copies of a file already here → Recycle Bin (the earliest copy stays)", Templates.FolderPageDetail(Find("duplicates")));
        Assert.Equal(@"Screenshots → Pictures\Screenshots\year-month", Templates.FolderPageDetail(Find("screenshots")));
        Assert.Equal(".dmg, .pkg, .exe, .msi and .msix older than 7 days → Recycle Bin", Templates.FolderPageDetail(Find("old-installers")));
        Assert.Equal(@"Word & text files → Documents\Docs", Templates.FolderPageDetail(Find("documents")));
        Assert.Equal(@"Files nothing above recognises, older than 30 days → Archive\Downloads\year-month", Templates.FolderPageDetail(Find("old-downloads")));
    }
}
