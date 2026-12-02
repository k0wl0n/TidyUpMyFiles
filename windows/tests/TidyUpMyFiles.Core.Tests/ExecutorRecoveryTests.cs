using System.Diagnostics;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Steps that fail halfway leave nothing behind that the person can't find or undo.</summary>
public sealed class ExecutorRecoveryTests : SandboxTest
{
    private readonly List<string> links = [];

    private static Rule MoveRule(string destination, ConflictPolicy policy) =>
        new("Move", new Condition.All([]), [new RuleAction.Move(destination, CreateFolders: true, policy)], AllowOverwrite: true);

    private ExecutionOutcome RunLocked(Rule rule, string file)
    {
        using var lockHandle = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return Run(rule, file);
    }

    [Fact]
    public void Overwrite_LockedSource_PutsTheOldFileBack()
    {
        var file = MakeFile("a.txt", contents: "new");
        var existing = MakeFile("a.txt", Path.Combine(Root, "Out"), "old");

        var outcome = RunLocked(MoveRule(Path.Combine(Root, "Out"), ConflictPolicy.Overwrite), file);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("in use", record.Message, StringComparison.Ordinal);
        Assert.Contains("back in place", record.Message, StringComparison.Ordinal);
        Assert.Equal("old", Read(existing));
        Assert.Equal("new", Read(file));
        Assert.Empty(Directory.GetFileSystemEntries(Trash.Folder));
    }

    [Fact]
    public void RenameExisting_LockedSource_PutsTheOldFileBackUnderItsName()
    {
        var file = MakeFile("a.txt", contents: "new");
        var existing = MakeFile("a.txt", Path.Combine(Root, "Out"), "old");

        var outcome = RunLocked(MoveRule(Path.Combine(Root, "Out"), ConflictPolicy.RenameExisting), file);

        Assert.Equal(ActivityStatus.Failed, outcome.Records[0].Status);
        Assert.Equal("old", Read(existing));
        Assert.False(File.Exists(Path.Combine(Root, "Out", "a 2.txt")));
        Assert.Equal("new", Read(file));
    }

    [Theory]
    [InlineData(ConflictPolicy.Overwrite)]
    [InlineData(ConflictPolicy.RenameExisting)]
    public void SourceInsideTheItemInTheWay_IsRefused_NothingRecycled(ConflictPolicy policy)
    {
        var outFolder = Path.Combine(Root, "Out");
        var file = MakeFile("Report", Path.Combine(outFolder, "Report"), "inside");

        var outcome = Run(MoveRule(outFolder, policy), file);

        Assert.Equal(ActivityStatus.Skipped, outcome.Records[0].Status);
        Assert.Contains("is inside it", outcome.Records[0].Message, StringComparison.Ordinal);
        Assert.Equal("inside", Read(file));
        Assert.False(Directory.Exists(Trash.Folder) && Directory.EnumerateFileSystemEntries(Trash.Folder).Any());
        Assert.False(Exists(Path.Combine(outFolder, "Report 2")));
    }

    [Fact]
    public void Trash_InUse_SaysInUse()
    {
        var file = MakeFile("busy.txt");
        Trash.FailWith = RecycleBin.Failure(file, unchecked((int)0x80270027));

        var outcome = Run(new Rule("Old", new Condition.All([]), [new RuleAction.Trash()]), file);

        Assert.Equal(ActivityStatus.Failed, outcome.Records[0].Status);
        Assert.Contains("in use", outcome.Records[0].Message, StringComparison.Ordinal);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Copy_FolderWithJunctionToItself_CopiesTheLink()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", folder, "a");
        var loop = Path.Combine(folder, "Loop");
        if (!TryCreateJunction(loop, folder))
        {
            return; // mklink is unavailable here, so there is nothing to check.
        }

        var watch = Stopwatch.StartNew();
        var outcome = Run(new Rule("Backup", new Condition.All([]),
            [new RuleAction.Copy(Path.Combine(Root, "Backup"), CreateFolders: true, ConflictPolicy.Rename)]), folder);
        watch.Stop();

        var copiedLoop = Path.Combine(Root, "Backup", "Project", "Loop");
        links.Add(copiedLoop);
        Assert.Equal(ActivityStatus.Done, outcome.Records[0].Status);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Equal("a", Read(Path.Combine(Root, "Backup", "Project", "a.txt")));
        Assert.NotNull(new DirectoryInfo(copiedLoop).LinkTarget);
        Assert.True(SameFolder(new DirectoryInfo(copiedLoop).LinkTarget!, folder));
    }

    [Fact]
    public void Copy_FailingHalfway_SendsTheUnfinishedCopyToTheTrash()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", folder, "a");
        var locked = MakeFile("z.txt", folder, "z");
        ExecutionOutcome outcome;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = Run(new Rule("Backup", new Condition.All([]),
                [new RuleAction.Copy(Path.Combine(Root, "Backup"), CreateFolders: true, ConflictPolicy.Rename)]), folder);
        }

        Assert.Equal(ActivityStatus.Failed, outcome.Records[0].Status);
        Assert.Contains("unfinished copy went to the Recycle Bin", outcome.Records[0].Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Root, "Backup", "Project")));
        Assert.True(Directory.Exists(Path.Combine(Trash.Folder, "Project")));
        Assert.True(File.Exists(locked));
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public void DisplacedItemThatCantGoBack_IsRecordedWithoutPointingAtTheSource(string verb)
    {
        var file = MakeFile("a.txt", contents: "new");
        var existing = MakeFile("a.txt", Path.Combine(Root, "Out"), "old");
        Trash.LockTrashedItems = true;
        RuleAction action = verb == "copy"
            ? new RuleAction.Copy(Path.Combine(Root, "Out"), CreateFolders: true, ConflictPolicy.Overwrite)
            : new RuleAction.Move(Path.Combine(Root, "Out"), CreateFolders: true, ConflictPolicy.Overwrite);
        var rule = new Rule("Replace", new Condition.All([]), [action], AllowOverwrite: true);

        var outcome = RunLocked(rule, file);
        Trash.ReleaseLocks();

        var record = Assert.Single(outcome.Records);
        var displaced = Path.Combine(Trash.Folder, "a.txt");
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Equal("old", Read(displaced));
        Assert.Equal("new", Read(file));
        Assert.Contains(displaced, record.Message, StringComparison.Ordinal);
        // Undo must only bring the replaced file back; it must never send away or move the file the step started from.
        var undo = Assert.IsType<UndoInfo>(record.Undo);
        Assert.Equal(UndoKind.MoveBack, undo.Kind);
        Assert.Equal(existing, undo.OriginalPath);
        Assert.Equal(displaced, undo.CurrentPath);
        AssertNoUndoPointsAtASource(outcome);
    }

    [Fact]
    public void Copy_OfALinkThatCantBeRemade_IsSkippedWithoutUndo()
    {
        var real = Path.Combine(Root, "Real");
        MakeFile("a.txt", real);
        var link = Path.Combine(Inbox, "Shortcut");
        if (!TryCreateJunction(link, real))
        {
            return; // mklink is unavailable here, so there is nothing to check.
        }

        var executor = new ActionExecutor(Store, Guard, Trash, new NoOpener(), allowShellScripts: false)
        {
            LinkCopier = (_, _) => throw new IOException("Windows refused"),
        };
        var rule = new Rule("Backup", new Condition.All([]),
            [new RuleAction.Copy(Path.Combine(Root, "Backup"), CreateFolders: true, ConflictPolicy.Rename)]);
        var facts = FileFactsReader.Read(link);
        var steps = new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, facts);

        var outcome = executor.Execute(steps, facts, rule, Store.BeginBatch("test", Inbox));

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Skipped, record.Status);
        Assert.Contains("is a link", record.Message, StringComparison.Ordinal);
        Assert.Null(record.Undo);
        Assert.Empty(outcome.ProducedPaths);
        Assert.False(Exists(Path.Combine(Root, "Backup", "Shortcut")));
    }

    /// <summary>No record's undo data may name the file a step started from as the thing to send away or move.</summary>
    private static void AssertNoUndoPointsAtASource(ExecutionOutcome outcome)
    {
        foreach (var record in outcome.Records.Where(record => record.Undo is not null))
        {
            Assert.NotEqual(record.SourcePath, record.Undo!.CurrentPath, StringComparer.OrdinalIgnoreCase);
        }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private bool TryCreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start);
        process?.WaitForExit();
        var created = process?.ExitCode == 0 && Directory.Exists(link);
        if (created)
        {
            links.Add(link);
        }

        return created;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Remove the links themselves first (inside the sandbox) so nothing ever walks through them.
            foreach (var link in links.Where(link => Directory.Exists(link) && new DirectoryInfo(link).LinkTarget is not null))
            {
                Directory.Delete(link);
            }
        }

        base.Dispose(disposing);
    }
}
