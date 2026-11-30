using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

public sealed class OrganizerTests : SandboxTest
{
    private static readonly Condition Everything = new Condition.All([]);

    private Organizer Make(WatchedFolder folder) =>
        new(new RulesConfig(Folders: [folder]), new AppSettings(), Store, Trash, new NoOpener(), Guard);

    private RuleAction.Move MoveTo(string folder) => new(Path.Combine(Root, folder), true, ConflictPolicy.Rename);

    private static Rule Live(string name, Condition condition, params RuleAction[] actions) =>
        new(name, condition, [.. actions], Mode: RuleMode.Live);

    [Fact]
    public void Candidates_SkipHiddenPartialExcludedAndProtectedItems_SortedLikeExplorer()
    {
        MakeFile("file10.txt");
        MakeFile("file2.txt");
        MakeFile(".hidden");
        MakeFile("movie.mp4.crdownload");
        MakeFile("big.iso");
        MakeFile("big.iso.part");
        MakeFile("keep-me.txt");
        MakeFile("Thumbs.db");
        var hidden = MakeFile("secret.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        MakeFile("inside.txt", Path.Combine(Inbox, "Sub"));
        MakeFile("config", Path.Combine(Inbox, ".git"));
        var folder = new WatchedFolder(Inbox, Exclude: ["keep*"]);

        var names = Make(folder).Candidates(folder).Select(Path.GetFileName);

        Assert.Equal(["file2.txt", "file10.txt", "Sub"], names);
        var nested = Make(folder with { IncludeSubfolders = true }).Candidates(folder with { IncludeSubfolders = true });
        Assert.Equal(["file2.txt", "file10.txt", "inside.txt", "Sub"], nested.Select(Path.GetFileName));
        Assert.Contains(Path.Combine(Inbox, "Sub", "inside.txt"), nested);
    }

    [Fact]
    public void Candidates_OfAProtectedFolder_AreEmpty()
    {
        var git = Path.Combine(Inbox, ".git");
        MakeFile("config", git);
        var folder = new WatchedFolder(git);

        Assert.Empty(Make(folder).Candidates(folder));
    }

    [Fact]
    public void FolderForRoot_ComparesCanonicalPaths()
    {
        var folder = new WatchedFolder(Inbox);
        var organizer = Make(folder);

        Assert.Equal(folder, organizer.FolderForRoot(Inbox.ToUpperInvariant() + "\\"));
        Assert.Null(organizer.FolderForRoot(Root));
    }

    [Fact]
    public void Process_RunsEveryLiveRuleInOrder_AndPreviewsFollowTheFile()
    {
        var file = MakeFile("scan.pdf");
        var folder = new WatchedFolder(Inbox, Rules:
        [
            Live("Rename", Everything, new RuleAction.Rename("Invoice.{ext}", ConflictPolicy.Rename)) with { ContinueMatching = true },
            Live("File", Everything, MoveTo("Bills")) with { ContinueMatching = true },
            new Rule("Later", Everything, [new RuleAction.Trash()]),
        ]);

        var result = Make(folder).Process([file], folder, "test");

        var moved = Path.Combine(Root, "Bills", "Invoice.pdf");
        Assert.True(File.Exists(moved));
        Assert.Equal(["rename", "move"], result.Records.Select(record => record.Action));
        Assert.All(result.Records, record => Assert.Equal(result.BatchId, record.BatchId));
        var preview = Assert.Single(result.Previews);
        Assert.Equal(moved, preview.File);
        Assert.Equal("Later", preview.RuleName);
        Assert.Contains(moved, result.ProducedPaths);
        Assert.Equal("test", Store.Runs()[0].Trigger);
    }

    [Fact]
    public void Process_AFailureStopsLaterRules_AndLeavesNoPreview()
    {
        var file = MakeFile("a.pdf");
        var folder = new WatchedFolder(Inbox, Rules:
        [
            Live("Missing", Everything, new RuleAction.Move(Path.Combine(Root, "Missing"), false, ConflictPolicy.Rename))
                with { ContinueMatching = true },
            Live("Then", Everything, MoveTo("Then")) with { ContinueMatching = true },
            new Rule("Preview", Everything, [new RuleAction.Trash()]),
        ]);

        var result = Make(folder).Process([file], folder, "test");

        Assert.Equal([ActivityStatus.Failed], result.Records.Select(record => record.Status));
        Assert.Empty(result.Previews);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Process_TreatPreviewAsLive_RunsPreviewRules()
    {
        var file = MakeFile("a.pdf");
        var folder = new WatchedFolder(Inbox, Rules: [new Rule("P", Everything, [MoveTo("Out")])]);

        var result = Make(folder).Process([file], folder, "test", treatPreviewAsLive: true);

        Assert.Equal([ActivityStatus.Done], result.Records.Select(record => record.Status));
        Assert.Empty(result.Previews);
    }

    [Fact]
    public void Process_SkipsMissingExcludedAndProtectedItems()
    {
        var excluded = MakeFile("keep.pdf");
        var git = MakeFile("x.pdf", Path.Combine(Inbox, ".git"));
        var folder = new WatchedFolder(Inbox, Exclude: ["keep*"], Rules: [Live("Bin", Everything, new RuleAction.Trash())]);

        var result = Make(folder).Process([excluded, git, Path.Combine(Inbox, "gone.pdf")], folder, "test");

        Assert.Empty(result.Records);
        Assert.Null(result.BatchId);
        Assert.True(File.Exists(excluded));
        Assert.True(File.Exists(git));
    }

    [Fact]
    public void Approve_RunsTheNamedRuleOnEachItemAsOneBatch()
    {
        var first = MakeFile("a.pdf");
        var second = MakeFile("b.pdf");
        var folder = new WatchedFolder(Inbox, Rules: [new Rule("PDF", new Condition.Kind(FileKind.Pdf), [MoveTo("PDF")])]);
        var organizer = Make(folder);
        var previews = organizer.Simulate(folder);
        Assert.Equal(2, previews.Count);

        var result = organizer.Approve(previews);

        Assert.Equal(2, result.Records.Count);
        Assert.All(result.Records, record => Assert.Equal(result.BatchId, record.BatchId));
        Assert.Equal("approved", Store.Runs()[0].Trigger);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.Empty(organizer.Undo.UndoBatch(result.BatchId!.Value));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void Approve_SkipsItemsWhoseRuleIsGone()
    {
        var file = MakeFile("a.pdf");
        var folder = new WatchedFolder(Inbox, Rules: [new Rule("PDF", Everything, [new RuleAction.Trash()])]);
        var organizer = Make(folder);
        var previews = organizer.Simulate(folder);
        organizer.Config = new RulesConfig(Folders: [folder with { Rules = [] }]);

        var result = organizer.Approve(previews);

        Assert.Empty(result.Records);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Simulate_OnlyRule_RunsThatRuleEvenWhenOff()
    {
        MakeFile("a.pdf");
        var off = new Rule("Off", Everything, [new RuleAction.Trash()], Enabled: false);
        var folder = new WatchedFolder(Inbox, Rules: [off]);
        var organizer = Make(folder);

        Assert.Empty(organizer.Simulate(folder));
        Assert.Equal("Off", Assert.Single(organizer.Simulate(folder, onlyRule: off, reportProgress: false)).RuleName);
    }

    private sealed record ItemSnapshot(
        string Path, long Size, long Created, long Modified, long Accessed, string Tags, ColorLabel Color, FileAttributes Attributes);

    private static List<ItemSnapshot> Snapshot(string root)
    {
        var items = new List<ItemSnapshot>();
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            // Listing a folder (which this snapshot does too) moves the folder's own last-access time, so only items'
            // last-access times are compared.
            var accessed = info is FileInfo ? info.LastAccessTimeUtc.Ticks : 0;
            var (created, modified) = (info.CreationTimeUtc.Ticks, info.LastWriteTimeUtc.Ticks);
            var (tags, color) = LastAccess.Preserving(path, () => (string.Join(",", FileTags.Read(path)), FileTags.ReadColor(path)));
            items.Add(new ItemSnapshot(path, info is FileInfo file ? file.Length : 0, created, modified, accessed, tags, color, info.Attributes));
        }

        return items;
    }

    [Fact]
    public void Simulate_ChangesNothing()
    {
        var old = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var paths = new[]
        {
            MakeFile("invoice.txt", contents: "Please pay INVOICE 42"),
            MakeFile("invoice copy.txt", contents: "Please pay INVOICE 42"),
            MakeFile("photo.jpg", contents: "not really a photo"),
            MakeFile("report.pdf", contents: "report"),
            MakeFile("deep.txt", Path.Combine(Inbox, "Sub"), "deep"),
        };
        FileTags.Write(paths[0], ["Inbox"]);
        FileTags.WriteColor(paths[3], ColorLabel.Red);
        foreach (var path in paths)
        {
            File.SetLastAccessTimeUtc(path, old);
        }

        var everyAction = new RuleAction[]
        {
            new RuleAction.Rename("{name} {added.year}.{ext}", ConflictPolicy.Rename),
            new RuleAction.AddTags(["Done"]), new RuleAction.RemoveTags(["Inbox"]), new RuleAction.SetColor(ColorLabel.Green),
            new RuleAction.Copy(Path.Combine(Root, "Copies"), true, ConflictPolicy.Rename),
            new RuleAction.Archive(Path.Combine(Root, "Zips"), ConflictPolicy.Rename),
            new RuleAction.MakeAlias(Path.Combine(Root, "Links")),
            new RuleAction.Extract(Path.Combine(Root, "Out"), ConflictPolicy.Rename),
            new RuleAction.Open(), new RuleAction.Shell("Remove-Item -LiteralPath $env:TIDYUP_FILE"),
            new RuleAction.Move(Path.Combine(Root, "Sorted", "{taken.year}"), true, ConflictPolicy.Overwrite),
            new RuleAction.Trash(),
        };
        var lookAtEverything = new Condition.Any(
        [
            new Condition.Contents(new TextMatch { Contains = "invoice" }),
            new Condition.Duplicate(true),
            new Condition.Size(new NumberMatch { GreaterThan = 0 }),
            new Condition.LastOpened(new DateMatch { OlderThanDays = 1 }),
            new Condition.Taken(new DateMatch { OlderThanDays = 1 }),
            new Condition.Tag(new TagMatch { Has = "Inbox" }),
            new Condition.Color(ColorLabel.Red),
            new Condition.IsEmpty(false),
            new Condition.Kind(FileKind.Image),
        ]);
        var folder = new WatchedFolder(Inbox, IncludeSubfolders: true, Rules:
        [
            new Rule("Everything", lookAtEverything, [.. everyAction], Mode: RuleMode.Live, ContinueMatching: true, AllowOverwrite: true),
            new Rule("Second", new Condition.All([]), [new RuleAction.Trash()]),
        ]);
        var organizer = new Organizer(new RulesConfig(Folders: [folder]), new AppSettings { AllowShellScripts = true }, Store, Trash,
            new NoOpener(), Guard);
        var before = Snapshot(Root);

        var previews = organizer.Simulate(folder);

        Assert.NotEmpty(previews);
        Assert.Contains(previews, preview => preview.RuleName == "Everything" && preview.File == paths[0]);
        var after = Snapshot(Root);
        Assert.Equal(before.Count, after.Count);
        foreach (var (was, now) in before.Zip(after))
        {
            Assert.Equal(was, now);
        }
        Assert.Empty(Store.Query());
        Assert.Empty(Store.Runs());
        Assert.False(Directory.Exists(Trash.Folder));
    }
}
