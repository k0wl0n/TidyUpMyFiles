using System.Diagnostics;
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
