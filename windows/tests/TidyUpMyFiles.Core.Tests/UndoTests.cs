using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using Xunit.Abstractions;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Ports the undo halves of ActionExecutorTests, MoreActionsTests and NewFeatureTests from the macOS tests.</summary>
public sealed class UndoTests(ITestOutputHelper output) : SandboxTest
{
    private static RuleAction.Move MoveTo(string destination, ConflictPolicy onConflict = ConflictPolicy.Rename) =>
        new(destination, CreateFolders: true, onConflict);

    private static Rule Rule(string name, Condition condition, params RuleAction[] actions) => new(name, condition, [.. actions]);

    private static readonly Condition Everything = new Condition.All([]);

    private ActivityRecord AddRecord(ActivityStatus status, UndoInfo undo, string action = "move", string? source = null) =>
        Store.Insert(new ActivityRecord
        {
            BatchId = Store.BeginBatch("test", Inbox),
            RuleName = "R",
            Action = action,
            Status = status,
            SourcePath = source ?? undo.OriginalPath,
            TargetPath = undo.CurrentPath,
            Undo = undo,
        });

    private ActivityRecord Reloaded(ActivityRecord record) => Store.Query().Single(stored => stored.Id == record.Id);

    [Fact]
    public void Move_UndoMovesBack()
    {
        var file = MakeFile("photo.jpg");
        var rule = Rule("Images", new Condition.Kind(FileKind.Image), MoveTo(Path.Combine(Root, "Pictures", "{added.year}")));
        var outcome = Run(rule, file);
        var moved = outcome.FinalPath!;
        Assert.True(File.Exists(moved));

        Undoer().UndoLast();

        Assert.True(File.Exists(file));
        Assert.False(File.Exists(moved));
        Assert.Equal(ActivityStatus.Undone, Store.Query()[0].Status);
    }

    [Fact]
    public void Overwrite_UndoBringsTheReplacedFileBack()
    {
        var file = MakeFile("a.pdf", contents: "new");
        var existing = MakeFile("a.pdf", Path.Combine(Root, "Out"), "old");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.Overwrite))
            with { AllowOverwrite = true };
        Run(rule, file);
        Assert.Equal("new", Read(existing));

        Undoer().UndoLast();

        Assert.Equal("new", Read(file));
        Assert.Equal("old", Read(existing));
        Assert.False(File.Exists(Path.Combine(Trash.Folder, "a.pdf")));
    }

    [Fact]
    public void RenameExisting_UndoSwapsBack()
    {
        var incoming = MakeFile("report.pdf", contents: "new");
        var existing = MakeFile("report.pdf", Path.Combine(Root, "Out"), "old");
        var rule = Rule("PDF", new Condition.Kind(FileKind.Pdf), MoveTo(Path.Combine(Root, "Out"), ConflictPolicy.RenameExisting));
        Run(rule, incoming);
        Assert.Equal("old", Read(Path.Combine(Root, "Out", "report 2.pdf")));

        Undoer().UndoLast();

        Assert.Equal("new", Read(incoming));
        Assert.Equal("old", Read(existing));
        Assert.False(File.Exists(Path.Combine(Root, "Out", "report 2.pdf")));
    }

    [Fact]
    public void Trash_UndoRestores()
    {
        var file = MakeFile("old.dmg");
        Run(Rule("Installers", new Condition.Kind(FileKind.Installer), new RuleAction.Trash(), new RuleAction.Open()), file);
        Assert.False(File.Exists(file));

        Undoer().UndoLast();

        Assert.True(File.Exists(file));
        Assert.Empty(Directory.GetFileSystemEntries(Trash.Folder));
    }

    [Fact]
    public void Trash_ItemGoneFromTheRecycleBin_FailsAndStaysDone()
    {
        var file = MakeFile("old.dmg");
        var outcome = Run(Rule("Installers", Everything, new RuleAction.Trash()), file);
        File.Delete(outcome.Records[0].Undo!.CurrentPath); // the person emptied the (sandbox) bin

        var error = Assert.ThrowsAny<Exception>(() => Undoer().UndoLast());

        Assert.Contains("already removed from the Recycle Bin", error.Message, StringComparison.Ordinal);
        Assert.Equal(ActivityStatus.Done, Reloaded(outcome.Records[0]).Status);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Move_FileGone_FailsWithItsLocation()
    {
        var file = MakeFile("a.pdf");
        var outcome = Run(Rule("PDF", Everything, MoveTo(Path.Combine(Root, "Out"))), file);
        File.Delete(outcome.FinalPath!);

        var error = Assert.ThrowsAny<Exception>(() => Undoer().UndoLast());

        Assert.StartsWith("The file is no longer at ", error.Message, StringComparison.Ordinal);
        Assert.Equal(ActivityStatus.Done, Reloaded(outcome.Records[0]).Status);
    }

    [Fact]
    public void Copy_UndoSendsTheCopyToTheTrash()
    {
        var file = MakeFile("notes.txt");
        Run(Rule("Backup", new Condition.Kind(FileKind.Document), new RuleAction.Copy(Path.Combine(Root, "Backup"), true, ConflictPolicy.Rename)), file);
        var copy = Path.Combine(Root, "Backup", "notes.txt");
        Assert.True(File.Exists(copy));

        Undoer().UndoLast();

        Assert.False(File.Exists(copy));
        Assert.True(File.Exists(file));
        Assert.Equal("hello", Read(Path.Combine(Trash.Folder, "notes.txt")));
    }

    [Fact]
    public void TrashCopy_ThatNamesTheSource_IsRefused()
    {
        var file = MakeFile("notes.txt");
        var record = AddRecord(ActivityStatus.Done, new UndoInfo { Kind = UndoKind.TrashCopy, OriginalPath = file, CurrentPath = file },
            action: "copy", source: file);

        Assert.ThrowsAny<Exception>(() => Undoer().Undo(record));

        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(Trash.Folder));
        Assert.Equal(ActivityStatus.Done, Reloaded(record).Status);
    }

    [Fact]
    public void Archive_UndoSendsTheZipToTheTrash()
    {
        var file = MakeFile("big log.txt", contents: string.Concat(Enumerable.Repeat("log line\n", 500)));
        var outcome = Run(Rule("Zip", Everything, new RuleAction.Archive("Zips", ConflictPolicy.Rename)), file);
        var zip = Path.Combine(Inbox, "Zips", "big log.txt.zip");
        Assert.Equal([ActivityStatus.Done], outcome.Records.Select(record => record.Status));
        Assert.True(File.Exists(zip));

        Undoer().UndoLast();

        Assert.False(File.Exists(zip));
        Assert.True(File.Exists(file), "the original stays");
    }

    [Fact]
    public void Extract_UndoSendsTheFolderToTheTrash()
    {
        var source = MakeFile("readme.txt", Path.Combine(Root, "Pack"), "inside");
        var zip = Path.Combine(Inbox, "Pack.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.GetDirectoryName(source)!, zip, default, includeBaseDirectory: true);
        Run(Rule("Unzip", new Condition.Kind(FileKind.Archive), new RuleAction.Extract("", ConflictPolicy.Rename)), zip);
        Assert.Equal("inside", Read(Path.Combine(Inbox, "Pack", "Pack", "readme.txt")));

        Undoer().UndoLast();

        Assert.False(Directory.Exists(Path.Combine(Inbox, "Pack")));
        Assert.True(File.Exists(zip), "the archive stays");
    }

    [Fact]
    public void TagsAndColor_UndoBatchRestoresThem()
    {
        var file = MakeFile("a.txt");
        FileTags.Write(file, ["Inbox"]);
        Run(Rule("Tags", Everything, new RuleAction.AddTags(["Done"]), new RuleAction.RemoveTags(["inbox"]),
            new RuleAction.SetColor(ColorLabel.Green)), file);
        Assert.Equal(["Done"], FileTags.Read(file));
        Assert.Equal(ColorLabel.Green, FileTags.ReadColor(file));

        var batch = Assert.NotNull(Store.LastUndoableBatch());
        Assert.Empty(Undoer().UndoBatch(batch));

        Assert.Equal(["Inbox"], FileTags.Read(file));
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(file));
    }

    [Fact]
    public void UndoBatch_ReversesAChain()
    {
        var file = MakeFile("report.pdf");
        Run(Rule("Chain", new Condition.Kind(FileKind.Pdf), new RuleAction.Rename("Final {name}.{ext}", ConflictPolicy.Rename),
            MoveTo("Sorted")), file);
        Assert.True(File.Exists(Path.Combine(Inbox, "Sorted", "Final report.pdf")));

        var batch = Assert.NotNull(Store.LastUndoableBatch());
        Assert.Empty(Undoer().UndoBatch(batch));

        Assert.True(File.Exists(file));
        Assert.Null(Store.LastUndoable());
    }

    [Fact]
    public void UndoBatch_RestoresEveryStepInReverse()
    {
        var report = MakeFile("report.pdf", contents: "report");
        var installer = MakeFile("setup.exe", contents: "installer");
        var notes = MakeFile("notes.txt", contents: "notes");
        var batch = Store.BeginBatch("test", Inbox);
        void RunInBatch(Rule rule, string path)
        {
            var facts = FileFactsReader.Read(path);
            var steps = new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, facts);
            Executor().Execute(steps, facts, rule, batch);
        }

        RunInBatch(Rule("Chain", Everything, new RuleAction.Rename("Final {name}.{ext}", ConflictPolicy.Rename),
            new RuleAction.AddTags(["Done"]), new RuleAction.SetColor(ColorLabel.Red), MoveTo(Path.Combine(Root, "Sorted"))), report);
        RunInBatch(Rule("Old", Everything, new RuleAction.Trash()), installer);
        RunInBatch(Rule("Backup", Everything, new RuleAction.Copy(Path.Combine(Root, "Backup"), true, ConflictPolicy.Rename)), notes);
        Assert.Equal(6, Store.RecordsInBatch(batch).Count(record => record.CanUndo));

        var failures = Undoer().UndoBatch(batch);

        Assert.Empty(failures);
        Assert.All(Store.RecordsInBatch(batch), record => Assert.Equal(ActivityStatus.Undone, record.Status));
        Assert.Equal(["notes.txt", "report.pdf", "setup.exe"], Directory.GetFiles(Inbox).Select(Path.GetFileName).Order());
        Assert.Empty(FileTags.Read(report));
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(report));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Root, "Sorted")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Root, "Backup")));
        Assert.Equal(["notes.txt"], Directory.GetFiles(Trash.Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void UndoBatch_ReportsWhatCouldNotBeUndone_AndUndoesTheRest()
    {
        var first = MakeFile("a.pdf");
        var second = MakeFile("b.pdf");
        var batch = Store.BeginBatch("test", Inbox);
        var rule = Rule("PDF", Everything, MoveTo(Path.Combine(Root, "Out")));
        foreach (var path in new[] { first, second })
        {
            var facts = FileFactsReader.Read(path);
            Executor().Execute(new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, facts), facts, rule, batch);
        }

        File.Delete(Path.Combine(Root, "Out", "a.pdf"));

        var failures = Undoer().UndoBatch(batch);

        var (record, error) = Assert.Single(failures);
        Assert.Equal(first, record.SourcePath);
        Assert.StartsWith("The file is no longer at ", error.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void Undo_NeverOverwrites_TakenNameGetsANumber()
    {
        var file = MakeFile("a.pdf", contents: "moved");
        var outcome = Run(Rule("PDF", Everything, MoveTo(Path.Combine(Root, "Out"))), file);
        MakeFile("a.pdf", contents: "someone else's");

        Undoer().UndoLast();

        Assert.Equal("someone else's", Read(file));
        Assert.Equal("moved", Read(Path.Combine(Inbox, "a 2.pdf")));
        var record = Reloaded(outcome.Records[0]);
        Assert.Equal(ActivityStatus.Undone, record.Status);
        Assert.Equal("Restored as a 2.pdf", record.Message);
    }

    [Fact]
    public void Undo_CaseOnlyRename_GoesBackThroughATemporaryName()
    {
        var file = MakeFile("report.PDF");
        Run(Rule("Lowercase", Everything, new RuleAction.Rename("{name}.pdf", ConflictPolicy.Rename)), file);
        Assert.Equal(["report.pdf"], Directory.GetFiles(Inbox).Select(Path.GetFileName));

        Undoer().UndoLast();

        Assert.Equal(["report.PDF"], Directory.GetFiles(Inbox).Select(Path.GetFileName));
        Assert.Equal(ActivityStatus.Undone, Store.Query()[0].Status);
        Assert.Equal("", Store.Query()[0].Message);
    }

    [Fact]
    public void FailedRecordWithDisplacedItem_IsUndoable()
    {
        // What a failed overwrite/rename_existing move leaves: the old item is still aside, the target is free.
        var target = Path.Combine(Root, "Out", "a.pdf");
        var aside = MakeFile("a 2.pdf", Path.Combine(Root, "Out"), "old");
        var record = AddRecord(ActivityStatus.Failed, new UndoInfo { Kind = UndoKind.MoveBack, OriginalPath = target, CurrentPath = aside });
        Assert.True(record.CanUndo);
        Assert.Equal(record.Id, Store.LastUndoable()?.Id);

        Undoer().UndoLast();

        Assert.Equal("old", Read(target));
        Assert.False(File.Exists(aside));
        Assert.Equal(ActivityStatus.Undone, Reloaded(record).Status);
    }

    [Fact]
    public void SkippedOrUndoneRecords_AreNotUndoable()
    {
        var file = MakeFile("a.pdf");
        var undo = new UndoInfo { Kind = UndoKind.MoveBack, OriginalPath = Path.Combine(Root, "a.pdf"), CurrentPath = file };
        var skipped = AddRecord(ActivityStatus.Skipped, undo);
        var undone = AddRecord(ActivityStatus.Undone, undo);

        Assert.False(skipped.CanUndo);
        Assert.False(undone.CanUndo);
        Assert.Null(Store.LastUndoable());
        Assert.Equal("Nothing to undo", Assert.ThrowsAny<Exception>(() => Undoer().Undo(skipped)).Message);
        Assert.Equal("Nothing to undo", Assert.ThrowsAny<Exception>(() => Undoer().UndoLast()).Message);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void CurrentSameAsOriginal_NothingToMove_RestoresTheDisplacedItem()
    {
        var file = MakeFile("a.pdf", contents: "kept");
        var displaced = MakeFile("a.pdf", Trash.Folder, "old");
        var record = AddRecord(ActivityStatus.Failed, new UndoInfo
        {
            Kind = UndoKind.MoveBack, OriginalPath = file, CurrentPath = file, DisplacedTrashPath = displaced,
        });

        Undoer().Undo(record);

        Assert.Equal("kept", Read(file));
        Assert.Equal("old", Read(Path.Combine(Inbox, "a 2.pdf")));
        Assert.False(File.Exists(displaced));
        Assert.Equal(ActivityStatus.Undone, Reloaded(record).Status);
    }

    [Fact]
    public void Undo_GoesThroughTheSafetyGuard()
    {
        var file = MakeFile("a.pdf");
        var intoAppData = AddRecord(ActivityStatus.Done, new UndoInfo
        {
            Kind = UndoKind.MoveBack, OriginalPath = Path.Combine(Root, "AppData", "a.pdf"), CurrentPath = file,
        });
        var fromGit = AddRecord(ActivityStatus.Done, new UndoInfo
        {
            Kind = UndoKind.MoveBack, OriginalPath = Path.Combine(Root, "b.pdf"), CurrentPath = MakeFile("b.pdf", Path.Combine(Inbox, ".git")),
        });

        Assert.IsType<SafetyRefusal>(Assert.ThrowsAny<Exception>(() => Undoer().Undo(intoAppData)));
        Assert.IsType<SafetyRefusal>(Assert.ThrowsAny<Exception>(() => Undoer().Undo(fromGit)));

        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(Path.Combine(Root, "AppData")));
        Assert.True(File.Exists(Path.Combine(Inbox, ".git", "b.pdf")));
        Assert.Equal(ActivityStatus.Done, Reloaded(intoAppData).Status);
    }

    [Theory]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAB12CD.txt", @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$IAB12CD.txt")]
    [InlineData(@"d:\$RECYCLE.BIN\S-1-5-21-9\$R0Q1W2E", @"d:\$RECYCLE.BIN\S-1-5-21-9\$I0Q1W2E")]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1\$RAB12CD\inside.txt", null)]
    [InlineData(@"C:\Users\me\$Recycle.Bin\S-1-5-21-1\$RAB12CD.txt", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1\$IAB12CD.txt", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1\notes.txt", null)]
    [InlineData(@"C:\$Recycle.Bin\$RAB12CD.txt", null)]
    [InlineData(@"\\?\C:\$Recycle.Bin\S-1-5-21-1\$RAB12CD.txt", @"C:\$Recycle.Bin\S-1-5-21-1\$IAB12CD.txt")]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R/../../../Windows/win.ini", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R/../../../Users/me/AppData/Local/x.txt", null)]
    [InlineData(@"C:\$Recycle.Bin\x/../../Users/me/Documents\$Rnotes.txt", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R\..\..\..\Windows\win.ini", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\..\S-1-5-22\$Rabc.txt", null)]
    [InlineData(@"C:/$Recycle.Bin/S-1-5-21/$Rabc.txt", null)]
    [InlineData(@"C:\$Recycle.Bin/S-1-5-21\$Rabc.txt", null)]
    [InlineData(@"\\?\C:\$Recycle.Bin\S-1-5-21\$R\..\..\..\Windows\win.ini", null)]
    [InlineData(@"C:\$RECYC~1.BIN\S-1-5-21-1\$RAB12CD.txt", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1\$RAB12CD.txt.", null)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1\$RAB:hidden", null)]
    [InlineData(@"C:\$Recycle.Bin\NotASid\$RAB12CD.txt", null)]
    public void RecycleBinIndexFile_OnlyForRealRecycleBinItems(string recycled, string? expected)
    {
        Assert.Equal(expected, UndoService.RecycleBinIndexFile(recycled));
    }

    /// <summary>A path that names the Recycle Bin but resolves to <paramref name="realPath"/>, written the way an attacker would.</summary>
    private static string ThroughTheBin(string realPath, string binPart, char separator = '/')
    {
        var drive = Path.GetPathRoot(realPath)!;
        var depth = binPart.Count(character => character is '\\' or '/') + 2;
        var climb = string.Join(separator, Enumerable.Repeat("..", depth));
        return drive + @"$Recycle.Bin\" + binPart + separator + climb + separator + realPath[drive.Length..].Replace('\\', separator);
    }

    public static TheoryData<string, char> TraversalShapes => new()
    {
        { @"S-1-5-21\$R", '/' },
        { @"S-1-5-21\$R", '\\' },
        { @"S-1-5-21\$Rx", '/' },
    };

    [Theory]
    [MemberData(nameof(TraversalShapes))]
    public void TraversalOutOfTheBin_IsRefused_AndNothingMoves(string binPart, char separator)
    {
        var victim = MakeFile("victim.txt", Path.Combine(Root, "AppData", "Local"), "precious");
        var plain = MakeFile("plain.txt", contents: "plain");
        var original = Path.Combine(Inbox, "restored.txt");

        foreach (var target in new[] { victim, plain })
        {
            var crafted = ThroughTheBin(target, binPart, separator);
            Assert.True(File.Exists(crafted), crafted); // Windows really resolves it to the sandbox file
            var record = AddRecord(ActivityStatus.Done,
                new UndoInfo { Kind = UndoKind.MoveBack, OriginalPath = original, CurrentPath = crafted }, action: "trash");

            var error = Assert.ThrowsAny<Exception>(() => Undoer().Undo(record));

            Assert.True(error is UndoException or SafetyRefusal, error.ToString());
            Assert.True(File.Exists(target));
            Assert.False(File.Exists(original));
            Assert.Equal(ActivityStatus.Done, Reloaded(record).Status);
        }

        Assert.Equal("precious", Read(victim));
        Assert.Equal("plain", Read(plain));
    }

    [Fact]
    public void TraversalInTheDisplacedPath_IsRefused_AndNothingMoves()
    {
        var file = MakeFile("a.pdf", contents: "kept");
        var victim = MakeFile("victim.txt", Path.Combine(Root, "AppData"), "precious");
        var record = AddRecord(ActivityStatus.Failed, new UndoInfo
        {
            Kind = UndoKind.MoveBack, OriginalPath = file, CurrentPath = file, DisplacedTrashPath = ThroughTheBin(victim, @"S-1-5-21\$R"),
        });

        var error = Assert.ThrowsAny<Exception>(() => Undoer().Undo(record));

        Assert.True(error is UndoException or SafetyRefusal, error.ToString());
        Assert.Equal("precious", Read(victim));
        Assert.False(File.Exists(Path.Combine(Inbox, "a 2.pdf")));
        Assert.Equal(ActivityStatus.Failed, Reloaded(record).Status);
    }

    [Fact]
    public void FolderTraversal_NeverDeletesAnIndexLookalike()
    {
        // <drive>:\$Recycle.Bin\x/../../<sandbox>/Inbox\$Rnotes.txt resolves into the inbox, beside a "$Inotes.txt" of the person's.
        var item = MakeFile("$Rnotes.txt", contents: "notes");
        var lookalike = MakeFile("$Inotes.txt", contents: "mine");
        var drive = Path.GetPathRoot(Inbox)!;
        var crafted = drive + @"$Recycle.Bin\x/../../" + Inbox[drive.Length..].Replace('\\', '/') + @"\$Rnotes.txt";
        Assert.True(File.Exists(crafted), crafted);
        var record = AddRecord(ActivityStatus.Done, new UndoInfo
        {
            Kind = UndoKind.MoveBack, OriginalPath = Path.Combine(Root, "Out", "notes.txt"), CurrentPath = crafted,
        }, action: "trash");

        var error = Assert.ThrowsAny<Exception>(() => Undoer().Undo(record));

        Assert.True(error is UndoException or SafetyRefusal, error.ToString());
        Assert.Equal("notes", Read(item));
        Assert.Equal("mine", Read(lookalike));
        Assert.False(Directory.Exists(Path.Combine(Root, "Out")));
    }

    [Fact]
    public void JunctionUnderAFakeRecycleBin_IsRefused()
    {
        var victim = MakeFile("victim.txt", Path.Combine(Root, "AppData"), "precious");
        var fakeBin = Path.Combine(Root, "$Recycle.Bin");
        Directory.CreateDirectory(fakeBin);
        var sid = Path.Combine(fakeBin, "S-1-5-21-1");
        Links.CreateJunction(sid, Path.Combine(Root, "AppData"));
        try
        {
            var crafted = Path.Combine(sid, "victim.txt");
            Assert.True(File.Exists(crafted));
            var record = AddRecord(ActivityStatus.Done, new UndoInfo
            {
                Kind = UndoKind.MoveBack, OriginalPath = Path.Combine(Inbox, "victim.txt"), CurrentPath = crafted,
            }, action: "trash");

            var error = Assert.ThrowsAny<Exception>(() => Undoer().Undo(record));

            Assert.True(error is UndoException or SafetyRefusal, error.ToString());
            Assert.Equal("precious", Read(victim));
            Assert.False(File.Exists(Path.Combine(Inbox, "victim.txt")));
        }
        finally
        {
            Directory.Delete(sid); // removes the junction only
        }
    }

    [RealRecycleBinFact]
    [Trait("Category", "RealRecycleBin")]
    public void RealRecycleBin_UndoMovesTheItemBackAndClearsItsIndexFile()
    {
        var file = MakeFile($"tidyup-undo-test-{Guid.NewGuid():N}.txt", contents: "recycle me");
        var trash = new SystemTrash();
        var batch = Store.BeginBatch("test", Inbox);
        var rule = Rule("Bin", Everything, new RuleAction.Trash());
        var facts = FileFactsReader.Read(file);
        var outcome = new ActionExecutor(Store, Guard, trash, new NoOpener(), allowShellScripts: false)
            .Execute(new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, facts), facts, rule, batch);
        var recycled = outcome.Records[0].Undo!.CurrentPath;
        var index = UndoService.RecycleBinIndexFile(recycled);
        output.WriteLine($"Recycled {file} to {recycled}; index {index}");
        Assert.NotNull(index);
        Assert.True(File.Exists(index));

        new UndoService(Store, trash, Guard).UndoLast();

        Assert.Equal("recycle me", Read(file));
        Assert.False(File.Exists(recycled));
        Assert.False(File.Exists(index));
    }
}
