using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Ports ActionExecutorTests (move, copy, rename, trash and conflicts) from the macOS tests.</summary>
public sealed class ExecutorTests : SandboxTest
{
    private static RuleAction.Move MoveTo(string destination, ConflictPolicy onConflict = ConflictPolicy.Rename, bool createFolders = true) =>
        new(destination, createFolders, onConflict);

    private static Rule Rule(string name, Condition condition, params RuleAction[] actions) =>
        new(name, condition, [.. actions]);

    private static readonly Condition Everything = new Condition.All([]);

    [Fact]
    public void Move_CreatesFoldersFromTokens_AndStoresUndo()
    {
        var file = MakeFile("photo.jpg");
        var year = DateTime.Now.Year;
        var rule = Rule("Images", new Condition.Kind(FileKind.Image), MoveTo(Path.Combine(Root, "Pictures", "{added.year}")))
            with { Mode = RuleMode.Live };

        var outcome = Run(rule, file);

        var moved = Path.Combine(Root, "Pictures", $"{year}", "photo.jpg");
        Assert.True(File.Exists(moved));
        Assert.False(File.Exists(file));
        Assert.Equal(moved, outcome.FinalPath);
        Assert.Equal([moved], outcome.ProducedPaths);
        var record = Assert.Single(Store.Query());
        Assert.Equal(ActivityStatus.Done, record.Status);
        Assert.Equal("move", record.Action);
        Assert.Equal(UndoKind.MoveBack, record.Undo?.Kind);
        Assert.Equal(file, record.Undo?.OriginalPath);
        Assert.Equal(moved, record.Undo?.CurrentPath);
    }

    [Fact]
    public void Move_WithoutCreateFolders_Fails()
    {
        var file = MakeFile("a.pdf");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Missing"), createFolders: false));

        var outcome = Run(rule, file);

        Assert.True(outcome.HadFailure);
        Assert.True(File.Exists(file));
        Assert.Contains("create_folders is off", outcome.Records[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Conflict_Skip_LeavesBothFiles()
    {
        var file = MakeFile("a.pdf", contents: "new");
        var existing = MakeFile("a.pdf", Path.Combine(Root, "Out"), "old");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.Skip));

        var outcome = Run(rule, file);

        Assert.Equal([ActivityStatus.Skipped], outcome.Records.Select(record => record.Status));
        Assert.Equal("a.pdf already exists", outcome.Records[0].Message);
        Assert.Equal("new", Read(file));
        Assert.Equal("old", Read(existing));
    }

    [Fact]
    public void Conflict_DetectionIgnoresCase()
    {
        var file = MakeFile("a.pdf", contents: "new");
        var existing = MakeFile("A.PDF", Path.Combine(Root, "Out"), "old");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.Skip));

        var outcome = Run(rule, file);

        Assert.Equal([ActivityStatus.Skipped], outcome.Records.Select(record => record.Status));
        Assert.Equal("new", Read(file));
        Assert.Equal("old", Read(existing));
    }

    [Fact]
    public void Conflict_Rename_AddsNumber()
    {
        var file = MakeFile("a.pdf", contents: "new");
        MakeFile("a.pdf", Path.Combine(Root, "Out"), "old");
        MakeFile("a 2.pdf", Path.Combine(Root, "Out"), "older");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out")));

        Run(rule, file);

        Assert.Equal("new", Read(Path.Combine(Root, "Out", "a 3.pdf")));
    }

    [Fact]
    public void Conflict_RenameExisting_MovesTheOldFileAside()
    {
        var file = MakeFile("a.pdf", contents: "new");
        var existing = MakeFile("a.pdf", Path.Combine(Root, "Out"), "old");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.RenameExisting));

        var outcome = Run(rule, file);

        var aside = Path.Combine(Root, "Out", "a 2.pdf");
        Assert.Equal("new", Read(existing));
        Assert.Equal("old", Read(aside));
        Assert.Equal(aside, outcome.Records[0].Undo?.DisplacedTrashPath);
    }

    [Fact]
    public void Overwrite_NeedsExplicitConfirmation()
    {
        var file = MakeFile("a.pdf", contents: "new");
        var existing = MakeFile("a.pdf", Path.Combine(Root, "Out"), "old");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.Overwrite));

        var refused = Run(rule, file);
        Assert.Equal("old", Read(existing));
        Assert.True(File.Exists(file));
        Assert.Equal(ActivityStatus.Skipped, refused.Records[0].Status);
        Assert.Equal("a.pdf exists and overwriting is not confirmed in this rule", refused.Records[0].Message);

        var outcome = Run(rule with { AllowOverwrite = true }, file);
        var trashed = Path.Combine(Trash.Folder, "a.pdf");
        Assert.Equal("new", Read(existing));
        Assert.Equal("old", Read(trashed));
        Assert.Equal(trashed, outcome.Records[0].Undo?.DisplacedTrashPath);
        Assert.Equal(file, outcome.Records[0].Undo?.OriginalPath);
    }

    [Fact]
    public void Rename_WithCounterToken()
    {
        var file = MakeFile("scan.pdf");
        MakeFile("Invoice 1.pdf");
        var rule = Rule("Rename", new Condition.Kind(FileKind.Pdf), new RuleAction.Rename("Invoice {counter}.{ext}", ConflictPolicy.Rename));

        Run(rule, file);

        Assert.True(File.Exists(Path.Combine(Inbox, "Invoice 2.pdf")));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Rename_SameName_IsSkipped()
    {
        var file = MakeFile("report.pdf");
        var rule = Rule("Rename", Everything, new RuleAction.Rename("{name}.{ext}", ConflictPolicy.Rename));

        var outcome = Run(rule, file);

        Assert.Equal("Name already matches", outcome.Records[0].Message);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Rename_CaseOnly_Renames()
    {
        var file = MakeFile("report.PDF");
        var rule = Rule("Lowercase", Everything, new RuleAction.Rename("{name}.pdf", ConflictPolicy.Rename));

        var outcome = Run(rule, file);

        var renamed = Path.Combine(Inbox, "report.pdf");
        Assert.Equal(ActivityStatus.Done, outcome.Records[0].Status);
        Assert.Equal(["report.pdf"], Directory.GetFiles(Inbox).Select(Path.GetFileName));
        Assert.False(File.Exists(Path.Combine(Inbox, "report 2.pdf")));
        Assert.Equal(renamed, outcome.FinalPath);
        Assert.Equal(file, outcome.Records[0].Undo?.OriginalPath);
    }

    [Fact]
    public void Trash_StopsEverythingAfterIt_AndStoresUndo()
    {
        var file = MakeFile("old.dmg");
        var rule = Rule("Installers", new Condition.Kind(FileKind.Installer), new RuleAction.Trash(), new RuleAction.Open());

        var outcome = Run(rule, file);

        Assert.Null(outcome.FinalPath);
        Assert.Equal(["trash"], outcome.Records.Select(record => record.Action));
        Assert.False(File.Exists(file));
        var trashed = Path.Combine(Trash.Folder, "old.dmg");
        Assert.True(File.Exists(trashed));
        Assert.Equal(UndoKind.MoveBack, outcome.Records[0].Undo?.Kind);
        Assert.Equal(trashed, outcome.Records[0].Undo?.CurrentPath);
    }

    [Fact]
    public void Trash_FailsWithoutRecycleBin_FileStays()
    {
        var file = MakeFile("big.iso");
        Trash.HasNoRecycleBin = true;
        var rule = Rule("Old", Everything, new RuleAction.Trash());

        var outcome = Run(rule, file);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("no Recycle Bin", record.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(file));
        Assert.Equal(file, outcome.FinalPath);
    }

    [Fact]
    public void Overwrite_WithoutRecycleBin_FailsAndKeepsBothFiles()
    {
        var file = MakeFile("a.pdf", contents: "new");
        var existing = MakeFile("a.pdf", Path.Combine(Root, "Out"), "old");
        Trash.HasNoRecycleBin = true;
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.Overwrite))
            with { AllowOverwrite = true };

        var outcome = Run(rule, file);

        Assert.Equal(ActivityStatus.Failed, outcome.Records[0].Status);
        Assert.Equal("new", Read(file));
        Assert.Equal("old", Read(existing));
    }

    [Fact]
    public void Move_LockedFile_IsLoggedFailed()
    {
        var file = MakeFile("busy.pdf");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out")));
        ExecutionOutcome outcome;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = Run(rule, file);
        }

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("in use", record.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Move_IntoLongPath_Works()
    {
        var file = MakeFile("deep.txt", contents: "deep");
        var destination = Root;
        while (destination.Length <= 300)
        {
            destination = Path.Combine(destination, new string('d', 40));
        }
        var rule = Rule("Deep", Everything, MoveTo(destination));

        var outcome = Run(rule, file);

        var moved = Path.Combine(destination, "deep.txt");
        Assert.True(destination.Length > 300);
        Assert.Equal(ActivityStatus.Done, outcome.Records[0].Status);
        Assert.Equal("deep", Read(moved));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Copy_StoresTrashCopyUndo()
    {
        var file = MakeFile("notes.txt");
        var rule = Rule("Backup", new Condition.Kind(FileKind.Document),
            new RuleAction.Copy(Path.Combine(Root, "Backup"), CreateFolders: true, ConflictPolicy.Rename));

        var outcome = Run(rule, file);

        var copy = Path.Combine(Root, "Backup", "notes.txt");
        Assert.True(File.Exists(copy));
        Assert.True(File.Exists(file));
        Assert.Equal(file, outcome.FinalPath);
        Assert.Equal(UndoKind.TrashCopy, outcome.Records[0].Undo?.Kind);
        Assert.Equal(copy, outcome.Records[0].Undo?.CurrentPath);
    }

    [Fact]
    public void Copy_Folder_CopiesEverythingInside()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", folder, "a");
        MakeFile("b.txt", Path.Combine(folder, "Sub"), "b");
        var rule = Rule("Backup", Everything,
            new RuleAction.Copy(Path.Combine(Root, "Backup"), CreateFolders: true, ConflictPolicy.Rename));

        Run(rule, folder);

        Assert.Equal("a", Read(Path.Combine(Root, "Backup", "Project", "a.txt")));
        Assert.Equal("b", Read(Path.Combine(Root, "Backup", "Project", "Sub", "b.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "a.txt")));
    }

    [Fact]
    public void Chain_RenameThenMove_FollowsTheFile()
    {
        var file = MakeFile("report.pdf");
        var rule = Rule("Chain", new Condition.Kind(FileKind.Pdf),
            new RuleAction.Rename("Final {name}.{ext}", ConflictPolicy.Rename),
            MoveTo("Sorted"));

        var outcome = Run(rule, file);

        var final = Path.Combine(Inbox, "Sorted", "Final report.pdf");
        Assert.True(File.Exists(final));
        Assert.Equal(final, outcome.FinalPath);
        Assert.Equal([ActivityStatus.Done, ActivityStatus.Done], outcome.Records.Select(record => record.Status));
    }

    [Fact]
    public void Chain_FollowsTheRealNameAfterAConflictRename()
    {
        var file = MakeFile("report.pdf");
        MakeFile("Final report.pdf");
        var rule = Rule("Chain", new Condition.Kind(FileKind.Pdf),
            new RuleAction.Rename("Final {name}.{ext}", ConflictPolicy.Rename),
            MoveTo("Sorted"));

        var outcome = Run(rule, file);

        Assert.True(File.Exists(Path.Combine(Inbox, "Sorted", "Final report 2.pdf")));
        Assert.Equal(Path.Combine(Inbox, "Sorted", "Final report 2.pdf"), outcome.FinalPath);
    }

    [Fact]
    public void AFailedStep_StopsTheRestOfTheRule()
    {
        var file = MakeFile("a.pdf");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf),
            MoveTo(Path.Combine(Root, "Missing"), createFolders: false),
            new RuleAction.Rename("b.pdf", ConflictPolicy.Rename));

        var outcome = Run(rule, file);

        Assert.Equal([ActivityStatus.Failed], outcome.Records.Select(record => record.Status));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ASkippedConflict_StopsTheRestOfTheRule()
    {
        var file = MakeFile("a.pdf");
        MakeFile("a.pdf", Path.Combine(Root, "Out"));
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf),
            MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.Skip),
            new RuleAction.Rename("b.pdf", ConflictPolicy.Rename));

        var outcome = Run(rule, file);

        Assert.Equal([ActivityStatus.Skipped], outcome.Records.Select(record => record.Status));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Move_AlreadyInPlace_IsSkipped()
    {
        var file = MakeFile("a.pdf");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Inbox.ToUpperInvariant()));

        var outcome = Run(rule, file);

        Assert.Equal("Already in place", outcome.Records[0].Message);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void RefusesProtectedLocations()
    {
        var file = MakeFile("config", Path.Combine(Inbox, ".git"));
        var outcome = Run(Rule("Bad", Everything, new RuleAction.Trash()), file);
        Assert.True(outcome.HadFailure);
        Assert.True(File.Exists(file));

        var app = Path.Combine(Root, "Apps", "Tool");
        MakeFile("tool.exe", app);
        MakeFile("tool.dll", app);
        var normal = MakeFile("x.txt");
        var intoApp = Rule("Bad", Everything, MoveTo(Path.Combine(app, "Contents")));
        Assert.True(Run(intoApp, normal).HadFailure);
        Assert.True(File.Exists(normal));
        Assert.False(Directory.Exists(Path.Combine(app, "Contents")));
    }

    [Fact]
    public void RefusesAppData()
    {
        var file = MakeFile("x.txt");
        var outcome = Run(Rule("Bad", Everything, MoveTo(Path.Combine(Root, "AppData", "Roaming"))), file);

        Assert.True(outcome.HadFailure);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ActionsOfLaterTasks_AreLoggedAsNotAvailableYet()
    {
        var file = MakeFile("a.txt");
        var outcome = Run(Rule("Open", Everything, new RuleAction.Open()), file);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("not available yet", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainWords_ExplainsCommonErrors()
    {
        var sharing = new IOException("The process cannot access the file.", unchecked((int)0x80070020));
        Assert.Contains("in use", ActionExecutor.PlainWords(sharing), StringComparison.Ordinal);
        Assert.Contains("the disk is full",
            ActionExecutor.PlainWords(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))),
            StringComparison.Ordinal);
        Assert.Contains("it's no longer there",
            ActionExecutor.PlainWords(new FileNotFoundException("Could not find file.")), StringComparison.Ordinal);
    }
}
