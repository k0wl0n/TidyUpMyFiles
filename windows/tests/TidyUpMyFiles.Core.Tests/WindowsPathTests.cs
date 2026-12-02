using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Windows shows and writes paths with <c>\</c>, and still reads rules.yaml files written with <c>/</c>.</summary>
[Collection("Environment")]
public sealed class WindowsPathTests : SandboxTest
{
    [Fact]
    public void Display_UsesBackslashes()
    {
        DemoHome.Run(Root, () =>
        {
            Assert.Equal(@"~\Documents\PDF", RuleEngine.Abbreviate(PathTools.ExpandTilde("~/Documents/PDF")));
            Assert.Equal(Path.Combine(Root, "Downloads"), new WatchedFolder("~/Downloads").DisplayPath);
            Assert.Equal(@"D:\Photos\2026", PathTools.WithNativeSeparators("D:/Photos/2026"));
            Assert.Equal(@"~\Archive\{added.year}", PathTools.WithNativeSeparators("~/Archive/{added.year}"));
        });
    }

    [Fact]
    public void ForDisplay_ExpandsTheDemoHome()
    {
        DemoHome.Run(Root, () =>
        {
            Assert.Equal(Root, PathTools.ForDisplay("~"));
            Assert.Equal(Path.Combine(Root, "Downloads"), PathTools.ForDisplay(@"~\Downloads"));
            Assert.Equal(Path.Combine(Root, "Pictures", "Screenshots"), PathTools.ForDisplay("~/Pictures/Screenshots"));
            Assert.Equal(Path.Combine(Root, "Archive") + @"\{added.year}", PathTools.ForDisplay("~/Archive/{added.year}"));
        });
    }

    [Fact]
    public void ForDisplay_ExpandsTheRealHomeWhenThereIsNoDemoHome()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        DemoHome.Run("", () => Assert.Equal(Path.Combine(profile, "Downloads"), PathTools.ForDisplay(@"~\Downloads")));
    }

    [Fact]
    public void ForDisplay_KeepsPathsOutsideTheHomeFolder()
    {
        DemoHome.Run(Root, () =>
        {
            Assert.Equal(@"D:\Photos\2026", PathTools.ForDisplay("D:/Photos/2026"));
            Assert.Equal(@"C:\Users\someone\Downloads", PathTools.ForDisplay(@"C:\Users\someone\Downloads"));
            Assert.Equal(@"\\nas\share\Scans", PathTools.ForDisplay(@"\\nas\share\Scans"));
            Assert.Equal(@"\\nas\share\Scans", PathTools.ForDisplay(@"\\?\UNC\nas\share\Scans"));
            Assert.Equal("", PathTools.ForDisplay(""));
        });
    }

    [Fact]
    public void ADestinationTypedAsAFullPath_IsStoredWithTheTildeAgain()
    {
        DemoHome.Run(Root, () =>
        {
            Assert.Equal(@"~\Pictures\Screenshots", RuleEngine.Abbreviate(PathTools.ForDisplay(@"~\Pictures\Screenshots")));
            Assert.Equal(@"~\Archive\{added.year}", RuleEngine.Abbreviate(Path.Combine(Root, "Archive", "{added.year}")));
            Assert.Equal(@"D:\Photos", RuleEngine.Abbreviate(@"D:\Photos"));
        });
    }

    [Fact]
    public void Templates_UseWindowsPaths()
    {
        using var pin = new PinnedScreenshotFolder(@"~\Pictures\Screenshots");
        foreach (var template in Templates.All)
        {
            Assert.DoesNotContain('/', template.FolderPath);
            Assert.DoesNotContain("~/", template.Detail, StringComparison.Ordinal);
            foreach (var move in template.Rule.Actions.OfType<RuleAction.Move>())
            {
                Assert.StartsWith(@"~\", move.Destination, StringComparison.Ordinal);
                Assert.DoesNotContain('/', move.Destination);
            }
        }

        var pdf = Templates.All.First(template => template.Id == "pdf");
        Assert.Equal(@"~\Downloads", pdf.FolderPath);
        Assert.Equal([new RuleAction.Move(@"~\Documents\PDF", true, ConflictPolicy.Rename)], pdf.Rule.Actions);
    }

    [Fact]
    public void ScreenshotFolder_IsAWindowsPath()
    {
        using var pin = new PinnedScreenshotFolder();
        Environment.SetEnvironmentVariable(PinnedScreenshotFolder.Variable, null);

        Assert.Equal(@"~\Pictures\Screenshots", ScreenshotLocation.FolderPath);
    }

    [Fact]
    public void MacStyleReadyMadeRule_IsStillRecognisedAndNotRewritten()
    {
        var pdf = Templates.All.First(template => template.Id == "pdf");
        var macRule = pdf.Rule with
        {
            TemplateId = null,
            Actions = new RuleAction[] { new RuleAction.Move("~/Documents/PDF", true, ConflictPolicy.Rename) },
        };
        var config = new RulesConfig(Folders: [new WatchedFolder("~/Downloads", Rules: [macRule])]);

        Assert.True(Templates.IsInstalled(pdf, config));
        Assert.False(Templates.Install(pdf, config).Added);
        var adopted = Templates.AdoptLegacyRules(config);
        Assert.Equal(1, adopted.Adopted);
        Assert.Empty(Templates.UpgradeUntouched(adopted.Config).Upgraded);
        Assert.Equal("~/Documents/PDF", ((RuleAction.Move)adopted.Config.Folders[0].Rules[0].Actions[0]).Destination);
        Assert.Equal("~/Downloads", adopted.Config.Folders[0].Path);
    }

    [Fact]
    public void MacStyleRulesFile_LoadsAndRuns()
    {
        const string yaml = """
            version: 1
            folders:
              - path: ~/Inbox
                rules:
                  - name: PDFs
                    mode: live
                    when: { extension: pdf }
                    do:
                      - move: ~/Sorted/PDF/{added.year}
            """;
        MakeFile("a.pdf");
        DemoHome.Run(Root, () =>
        {
            var config = RulesYaml.Decode(yaml);
            Assert.Equal("~/Inbox", config.Folders[0].Path);
            var organizer = new Organizer(config, new AppSettings(), Store, Trash, new NoOpener(), Guard);

            organizer.RunNow(config.Folders[0]);

            var sorted = Path.Combine(Root, "Sorted", "PDF", DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(File.Exists(Path.Combine(sorted, "a.pdf")));
            Assert.Contains("~/Sorted/PDF", RulesYaml.Encode(config), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RepeatedFolders_AreFoundHoweverTheyAreWritten()
    {
        DemoHome.Run(Root, () =>
        {
            var downloads = Path.Combine(Root, "Downloads");
            var config = new RulesConfig(Folders:
            [
                new WatchedFolder(@"~\Downloads"),
                new WatchedFolder(downloads.ToUpperInvariant()),
                new WatchedFolder(downloads.Replace('\\', '/')),
                new WatchedFolder(@"~\Documents"),
            ]);

            Assert.Equal([downloads], config.RepeatedFolders());
            Assert.Empty(new RulesConfig(Folders: [new WatchedFolder(@"~\Downloads")]).RepeatedFolders());
        });
    }
}
