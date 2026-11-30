using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Ports PreviewInspectorTests (NewFeatureTests.swift) and testPreviewPredictsTheExistingFileStepsAside.</summary>
public sealed class PreviewInspectorTests : SandboxTest
{
    private PreviewItem Item(string file, IReadOnlyList<RuleAction> actions, bool allowOverwrite = false)
    {
        var rule = new Rule("R", new Condition.All([]), [.. actions], AllowOverwrite: allowOverwrite);
        var steps = new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, FileFactsReader.Read(file));
        return new PreviewItem(Inbox, file, "R", [.. steps], allowOverwrite);
    }

    private RuleAction.Move MoveTo(string folder, ConflictPolicy policy = ConflictPolicy.Rename) =>
        new(Path.Combine(Root, folder), CreateFolders: true, policy);

    private static PreviewDetail InspectOne(PreviewItem item) => PreviewInspector.Inspect([item])[0];

    [Fact]
    public void PlainMoveIntoNewFolder()
    {
        var detail = InspectOne(Item(MakeFile("a.pdf"), [MoveTo("PDF")]));

        Assert.Equal(Path.Combine(Root, "PDF", "a.pdf"), detail.FinalLocation);
        Assert.True(detail.CreatesFolder);
        Assert.False(detail.HasConflict);
        Assert.Equal(new PreviewConflict.None(), detail.Steps[0].Conflict);
    }

    [Fact]
    public void NameTakenOnDiskAndWithinTheBatch()
    {
        MakeFile("a.pdf", Path.Combine(Root, "PDF"), "already there");
        var first = Item(MakeFile("a.pdf"), [MoveTo("PDF")]);
        var second = Item(MakeFile("a.pdf", Path.Combine(Inbox, "Sub")), [MoveTo("PDF")]);

        var details = PreviewInspector.Inspect([first, second]);

        Assert.Equal(new PreviewConflict.Numbered("a 2.pdf"), details[0].Steps[0].Conflict);
        Assert.Equal(new PreviewConflict.Numbered("a 3.pdf"), details[1].Steps[0].Conflict);
        Assert.False(details[0].CreatesFolder);
    }

    [Fact]
    public void NameTakenIgnoresCase()
    {
        MakeFile("A.PDF", Path.Combine(Root, "PDF"));

        var detail = InspectOne(Item(MakeFile("a.pdf"), [MoveTo("PDF")]));

        Assert.Equal(new PreviewConflict.Numbered("a 2.pdf"), detail.Steps[0].Conflict);
    }

    [Fact]
    public void SkipAndBlockedOverwriteStayPut()
    {
        MakeFile("a.pdf", Path.Combine(Root, "PDF"));
        var skip = InspectOne(Item(MakeFile("a.pdf"), [MoveTo("PDF", ConflictPolicy.Skip)]));
        Assert.Equal(new PreviewConflict.Skipped(), skip.Steps[0].Conflict);
        Assert.Null(skip.FinalLocation);
        Assert.True(skip.IsBlocked);

        var blocked = InspectOne(Item(MakeFile("a.pdf"), [MoveTo("PDF", ConflictPolicy.Overwrite)]));
        Assert.Equal(new PreviewConflict.Blocked(), blocked.Steps[0].Conflict);
        var replaces = InspectOne(Item(MakeFile("a.pdf"), [MoveTo("PDF", ConflictPolicy.Overwrite)], allowOverwrite: true));
        Assert.Equal(new PreviewConflict.Replaces(), replaces.Steps[0].Conflict);
    }

    [Fact]
    public void RenameThenMoveAndTrash()
    {
        var file = MakeFile("scan.pdf");
        var chain = InspectOne(Item(file, [new RuleAction.Rename("Invoice.{ext}", ConflictPolicy.Rename), MoveTo("Bills")]));
        Assert.Equal(Path.Combine(Root, "Bills", "Invoice.pdf"), chain.FinalLocation);
        Assert.True(chain.NameChanges);
        Assert.Equal(Path.Combine(Root, "Bills"), chain.DestinationFolder);

        var trashed = InspectOne(Item(file, [new RuleAction.Trash()]));
        Assert.True(trashed.GoesToTrash);
        Assert.Null(trashed.FinalLocation);
    }

    [Fact]
    public void PredictsTheExistingFileStepsAside()
    {
        MakeFile("a.pdf", Path.Combine(Root, "Out"));
        var detail = InspectOne(Item(MakeFile("a.pdf"), [MoveTo("Out", ConflictPolicy.RenameExisting)]));

        Assert.Equal(new PreviewConflict.MovesExistingAside("a 2.pdf"), detail.Steps[0].Conflict);
        Assert.Equal("a.pdf", Path.GetFileName(detail.FinalLocation));
    }

    [Fact]
    public void ShortcutZipAndExtractNamesMatchWhatTheExecutorMakes()
    {
        var file = MakeFile("Pack.zip");
        MakeFile("Pack.zip alias.lnk", Path.Combine(Root, "Links"));

        var detail = InspectOne(Item(file, [
            new RuleAction.MakeAlias(Path.Combine(Root, "Links")),
            new RuleAction.Archive(Path.Combine(Root, "Zips"), ConflictPolicy.Rename),
            new RuleAction.Extract(Path.Combine(Root, "Out"), ConflictPolicy.Rename),
        ]));

        Assert.Equal(new PreviewConflict.Numbered("Pack.zip alias 2.lnk"), detail.Steps[0].Conflict);
        Assert.Equal(Path.Combine(Root, "Zips", "Pack.zip.zip"), detail.Steps[1].FinalTo);
        Assert.Equal(Path.Combine(Root, "Out", "Pack"), detail.Steps[2].FinalTo);
        Assert.Equal(file, detail.FinalLocation);
    }

    [Fact]
    public void ReadsSizeAndKind_AndChangesNothing()
    {
        var file = MakeFile("a.pdf", contents: "12345");
        var before = Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories).Order().ToList();

        var detail = InspectOne(Item(file, [MoveTo("PDF")]));

        Assert.Equal(5, detail.Size);
        Assert.Equal(FileKind.Pdf, detail.Kind);
        Assert.NotNull(detail.Modified);
        Assert.Equal(before, Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories).Order());
    }
}
