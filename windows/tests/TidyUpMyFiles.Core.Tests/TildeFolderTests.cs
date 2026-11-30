using System.Diagnostics;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Watch;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>A folder stored as <c>~/Inbox</c> means the Inbox in the home folder, everywhere in Core.</summary>
[Collection("Environment")]
public sealed class TildeFolderTests : SandboxTest
{
    private Organizer MakeOrganizer(string folderText, RuleMode mode)
    {
        var rule = new Rule("All", new Condition.All([]),
            [new RuleAction.Move(Path.Combine(Root, "Out"), true, ConflictPolicy.Rename)], Mode: mode);
        var folder = new WatchedFolder(folderText, Rules: [rule]);
        return new Organizer(new RulesConfig(Folders: [folder]), new AppSettings { StableSeconds = 0.2 }, Store, Trash, new NoOpener(), Guard);
    }

    [Theory]
    [InlineData("~/Inbox")]
    [InlineData(@"~\Inbox")]
    public void Simulate_And_RunNow_FindFilesInTildeFolder(string folderText)
    {
        MakeFile("a.txt");
        DemoHome.Run(Root, () =>
        {
            var organizer = MakeOrganizer(folderText, RuleMode.Live);
            var folder = organizer.Config.Folders[0];

            Assert.Single(organizer.Simulate(folder));
            organizer.RunNow(folder);

            Assert.True(Exists(Path.Combine(Root, "Out", "a.txt")));
        });
    }

    [Fact]
    public void Approve_WorksForTildeFolder()
    {
        MakeFile("a.txt");
        DemoHome.Run(Root, () =>
        {
            var organizer = MakeOrganizer("~/Inbox", RuleMode.Preview);
            var previews = organizer.Simulate(organizer.Config.Folders[0]);

            organizer.Approve(previews);

            Assert.True(Exists(Path.Combine(Root, "Out", "a.txt")));
        });
    }

    [Fact]
    public void Run_RecordsTheFolderAsWritten_AndApproveStillWorks()
    {
        MakeFile("a.txt");
        DemoHome.Run(Root, () =>
        {
            var organizer = MakeOrganizer("~/Inbox", RuleMode.Preview);
            var folder = organizer.Config.Folders[0];

            var result = organizer.Process(organizer.Candidates(folder), folder, "test");
            var preview = Assert.Single(result.Previews);
            Assert.Equal("~/Inbox", preview.FolderPath);

            organizer.Approve(result.Previews);
            Assert.True(Exists(Path.Combine(Root, "Out", "a.txt")));
            Assert.Equal("~/Inbox", Store.Runs()[0].Folder);
        });
    }

    [Fact]
    public void WatchService_WatchesTildeFolder()
    {
        DemoHome.Run(Root, () =>
        {
            var service = new WatchService(MakeOrganizer(@"~\Inbox", RuleMode.Live), _ => { });
            try
            {
                service.Restart();
                Thread.Sleep(300);
                MakeFile("new.txt");

                var watch = Stopwatch.StartNew();
                while (watch.Elapsed < TimeSpan.FromSeconds(8) && !Exists(Path.Combine(Root, "Out", "new.txt")))
                {
                    Thread.Sleep(25);
                }

                Assert.True(Exists(Path.Combine(Root, "Out", "new.txt")));
            }
            finally
            {
                service.Stop();
            }
        });
    }
}
