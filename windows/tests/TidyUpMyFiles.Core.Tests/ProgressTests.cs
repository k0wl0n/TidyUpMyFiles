using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Ports the organizer parts of ProgressTests.swift (the folder-size test is in FileFactsTests).</summary>
public sealed class ProgressTests : SandboxTest
{
    private sealed class Events
    {
        private readonly Lock gate = new();
        private readonly List<WorkProgress> items = [];

        public void Add(WorkProgress progress)
        {
            lock (gate)
            {
                items.Add(progress);
            }
        }

        public IReadOnlyList<WorkProgress> All
        {
            get
            {
                lock (gate)
                {
                    return [.. items];
                }
            }
        }
    }

    private (Organizer Organizer, WatchedFolder Folder) Make(params Rule[] rules)
    {
        var folder = new WatchedFolder(Inbox, Rules: [.. rules]);
        return (new Organizer(new RulesConfig(Folders: [folder]), new AppSettings(), Store, Trash, new NoOpener(), Guard), folder);
    }

    private static Rule TrashPdfs() => new("PDF", new Condition.Kind(FileKind.Pdf), [new RuleAction.Trash()]);

    [Fact]
    public void SimulationReportsStartAndFinish()
    {
        for (var index = 0; index < 25; index++)
        {
            MakeFile($"file{index}.pdf");
        }

        var (organizer, folder) = Make(TrashPdfs());
        var events = new Events();
        organizer.Progress += events.Add;

        Assert.Equal(25, organizer.Simulate(folder).Count);
        var all = events.All;
        Assert.Equal(0, all[0].Done);
        Assert.Equal(25, all[0].Total);
        Assert.True(all[^1].Finished);
        Assert.Equal(25, all[^1].Done);
        Assert.All(all, progress => Assert.Equal(WorkKind.Simulating, progress.Kind));
    }

    [Fact]
    public void RuleEditorPreviewStaysQuiet()
    {
        MakeFile("a.pdf");
        var (organizer, folder) = Make(TrashPdfs());
        var events = new Events();
        organizer.Progress += events.Add;

        organizer.Simulate(folder, onlyRule: folder.Rules[0], reportProgress: false);

        Assert.Empty(events.All);
    }

    [Fact]
    public void ReportsAreThrottled_ButStartAndEndAlwaysArrive()
    {
        for (var index = 0; index < 200; index++)
        {
            MakeFile($"file{index}.txt");
        }

        var (organizer, folder) = Make(new Rule("Name", new Condition.Name(new TextMatch { Contains = "file" }), [new RuleAction.Trash()]));
        var events = new Events();
        organizer.Progress += events.Add;
        var started = DateTime.UtcNow;

        organizer.Simulate(folder);

        var elapsed = DateTime.UtcNow - started;
        var all = events.All;
        Assert.True(all.Count <= 3 + (int)(elapsed.TotalSeconds * 10), $"{all.Count} reports in {elapsed.TotalMilliseconds} ms");
        Assert.Equal(0, all[0].Done);
        Assert.True(all[^1].Finished);
    }

    [Fact]
    public void TidyRunReportsTidyingAndWatchReportsCheckingNewFiles()
    {
        var file = MakeFile("a.txt");
        var (organizer, folder) = Make(new Rule("None", new Condition.Name(new TextMatch { Contains = "zzz" }), [new RuleAction.Trash()]));
        var events = new Events();
        organizer.Progress += events.Add;

        organizer.RunNow(folder);
        organizer.Process([file], folder, "watch");

        Assert.Contains(events.All, progress => progress.Kind == WorkKind.Tidying);
        Assert.Contains(events.All, progress => progress.Kind == WorkKind.CheckingNewFiles);
    }

    [Fact]
    public void CancelStopsATidyRunEarly()
    {
        for (var index = 0; index < 40; index++)
        {
            MakeFile($"file{index}.txt");
        }

        var (organizer, folder) = Make(new Rule("Move", new Condition.All([]),
            [new RuleAction.Move(Path.Combine(Root, "Out"), true, ConflictPolicy.Rename)], Mode: RuleMode.Live));

        // The reporter is throttled; cancel before the first item instead of from a progress report.
        organizer.Cancel();
        Assert.True(organizer.IsCancelled);
        var result = organizer.RunNow(folder);
        Assert.Empty(result.Records);
        Assert.Equal(40, Directory.GetFiles(Inbox).Length);

        organizer.ResetCancel();
        Assert.Equal(40, organizer.RunNow(folder).Records.Count);
    }
}
