using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>The user guide's "Preview → Live" steps, run for real on temporary folders. Ports LiveModeTests.swift.</summary>
public sealed class LiveModeTests : SandboxTest
{
    private Rule PdfRule(RuleMode mode) =>
        new("PDFs", new Condition.Kind(FileKind.Pdf), [new RuleAction.Move(Path.Combine(Root, "PDF"), true, ConflictPolicy.Rename)],
            Mode: mode);

    private Organizer Organizer(WatchedFolder folder) => new(new RulesConfig(Folders: [folder]), new AppSettings(), Store, Trash,
        new NoOpener(), Guard);

    [Fact]
    public void PreviewRuleWaits_AndLiveRuleReallyMovesFiles()
    {
        var file = MakeFile("bill.pdf");
        var moved = Path.Combine(Root, "PDF", "bill.pdf");

        var previewFolder = new WatchedFolder(Inbox, Rules: [PdfRule(RuleMode.Preview)]);
        var preview = Organizer(previewFolder).RunNow(previewFolder);
        Assert.Single(preview.Previews);
        Assert.Empty(preview.Records);
        Assert.True(File.Exists(file), "nothing moves in preview");

        var liveFolder = new WatchedFolder(Inbox, Rules: [PdfRule(RuleMode.Live)]);
        var live = Organizer(liveFolder).RunNow(liveFolder);
        Assert.Equal([ActivityStatus.Done], live.Records.Select(record => record.Status));
        Assert.Empty(live.Previews);
        Assert.False(File.Exists(file), "live really moves the file");
        Assert.Equal("hello", Read(moved));
        Assert.Equal(1, Store.Runs()[0].Count(ActivityStatus.Done));

        Organizer(liveFolder).Undo.UndoLast();
        Assert.True(File.Exists(file), "Undo puts it back");
        Assert.False(File.Exists(moved));
    }

    [Fact]
    public void TurnThemOnMakesReadyMadeRulesLive()
    {
        var pdf = Templates.All.First(template => template.Id == "pdf");
        var config = Templates.Install(pdf, new RulesConfig(), Inbox).Config;
        Assert.Equal(RuleMode.Preview, config.Folders[0].Rules[0].Mode);

        var live = Templates.MakeRecommendedLive(config);

        Assert.Equal(1, live.Changed);
        Assert.Equal(RuleMode.Live, live.Config.Folders[0].Rules[0].Mode);
    }
}
