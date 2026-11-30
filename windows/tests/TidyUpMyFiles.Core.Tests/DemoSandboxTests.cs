using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>
/// In demo mode nothing outside the demo home may be read or changed. Only guard checks look at the real
/// profile; anything that would move files uses folders inside the test's temporary folder.
/// </summary>
[Collection("Environment")]
public sealed class DemoSandboxTests : SandboxTest
{
    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private string DemoRoot => Path.Combine(Root, "demo");

    private string Outside => Path.Combine(Root, "outside");

    [Fact]
    public void DemoMode_RefusesTheRealDownloadsForWatching()
    {
        DemoHome.Run(DemoRoot, () =>
        {
            var refusal = Assert.Throws<SafetyRefusal>(() => new SafetyGuard().Check(Path.Combine(Profile, "Downloads")));

            Assert.Equal(SafetyRefusalKind.OutsideDemoHome, refusal.Kind);
            Assert.StartsWith("Demo mode only works inside ", refusal.Message, StringComparison.Ordinal);
            Assert.Contains(DemoRoot, refusal.Message, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void DemoMode_RefusesTheRealProfileAsADestination()
    {
        DemoHome.Run(DemoRoot, () =>
        {
            var file = Path.Combine(DemoRoot, "Downloads", "a.pdf");

            var refusal = Assert.Throws<SafetyRefusal>(() =>
                new SafetyGuard().CheckMove(file, Path.Combine(Profile, "Documents", "PDF")));

            Assert.Equal(SafetyRefusalKind.OutsideDemoHome, refusal.Kind);
        });
    }

    [Fact]
    public void DemoMode_AllowsTheDemoHomeAndEverythingInIt()
    {
        DemoHome.Run(DemoRoot, () =>
        {
            var guard = new SafetyGuard(DemoRoot, [Path.Combine(DemoRoot, "AppData")]);

            Assert.True(guard.IsAllowed(DemoRoot));
            Assert.True(guard.IsAllowed(Path.Combine(DemoRoot, "Downloads")));
            Assert.True(guard.IsAllowed(PathTools.ExpandTilde("~/Documents/PDF")));
            Assert.False(guard.IsAllowed(Outside));
        });
    }

    [Fact]
    public void NormalMode_RealDownloadsIsStillAllowed()
    {
        DemoHome.Run("", () => Assert.True(new SafetyGuard().IsAllowed(Path.Combine(Profile, "Downloads"))));
    }

    [Fact]
    public void DemoMode_ExecutorLeavesAFileWhoseDestinationIsOutside()
    {
        var file = MakeFile("a.pdf", Path.Combine(DemoRoot, "Downloads"));
        DemoHome.Run(DemoRoot, () =>
        {
            var rule = new Rule("PDF", new Condition.All([]), [new RuleAction.Move(Outside, true, ConflictPolicy.Rename)]);

            Run(rule, file);

            Assert.True(File.Exists(file));
            Assert.False(Directory.Exists(Outside));
        });
    }

    [Fact]
    public void DemoMode_OrganizerSkipsAWatchedFolderOutside()
    {
        MakeFile("a.pdf", Outside);
        DemoHome.Run(DemoRoot, () =>
        {
            var rule = new Rule("All", new Condition.All([]),
                [new RuleAction.Move("~/Sorted", true, ConflictPolicy.Rename)], Mode: RuleMode.Live);
            var folder = new WatchedFolder(Outside, Rules: [rule]);
            var organizer = new Organizer(new RulesConfig(Folders: [folder]), new AppSettings(), Store, Trash, new NoOpener(), Guard);

            Assert.Empty(organizer.Simulate(folder));
            organizer.RunNow(folder);

            Assert.True(File.Exists(Path.Combine(Outside, "a.pdf")));
        });
    }
}
