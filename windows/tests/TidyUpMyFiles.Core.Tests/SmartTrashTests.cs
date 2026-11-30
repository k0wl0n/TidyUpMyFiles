using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Trash;
using Xunit.Abstractions;

namespace TidyUpMyFiles.Core.Tests;

public sealed class SmartTrashTests(ITestOutputHelper output) : SandboxTest
{
    private const string BinFolder = @"C:\$Recycle.Bin\S-1-5-21-1111-2222-3333-1001";

    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_767_225_600);

    private static TrashItem Item(string name, double daysAgo, long size) =>
        new($@"C:\t\{name}", null, Now.AddDays(-daysAgo), size);

    private string TrashFolder => Path.Combine(Root, "FakeTrash");

    [Fact]
    public void Plan_AgeLimit()
    {
        var settings = new SmartTrashSettings { OlderThanDays = 30 };

        var plan = SmartTrash.Plan([Item("old", 40, 1), Item("new", 2, 1)], settings, Now);

        Assert.Equal(["old"], plan.Items.Select(item => Path.GetFileName(item.Path)));
    }

    [Fact]
    public void Plan_SizeCapRemovesOldestFirst()
    {
        var settings = new SmartTrashSettings { OlderThanDays = 365, MaxSizeGB = 1 };
        TrashItem[] items = [Item("a", 10, 600_000_000), Item("b", 5, 600_000_000), Item("c", 1, 300_000_000)];

        var plan = SmartTrash.Plan(items, settings, Now);

        Assert.Equal(["a"], plan.Items.Select(item => Path.GetFileName(item.Path)));
        Assert.Equal(600_000_000, plan.TotalBytes);
    }

    [Fact]
    public void Empty_OnlyRemovesItemsInsideTheTrashFolder()
    {
        var inTrash = MakeFile("old.txt", TrashFolder);
        var outside = MakeFile("keep.txt");
        var smartTrash = new SmartTrash(new FolderTrashListing(TrashFolder));

        var scanned = smartTrash.Scan();
        Assert.Equal(["old.txt"], scanned.Select(item => Path.GetFileName(item.Path)));

        var plan = new SmartTrashPlan([.. scanned, new TrashItem(outside, null, DateTimeOffset.MinValue, 1)]);
        var (removed, failures) = smartTrash.Empty(plan);

        Assert.Single(removed);
        Assert.False(Exists(inTrash));
        Assert.True(Exists(outside), "nothing outside the Trash folder is ever deleted");
        Assert.Equal(outside, Assert.Single(failures).Item1.Path);
    }

    [Fact]
    public void Empty_KeepsGoingAfterAFailure()
    {
        var first = MakeFile("first.txt", TrashFolder);
        var second = MakeFile("second.txt", TrashFolder);
        var listing = new FolderTrashListing(TrashFolder);
        var missing = new TrashItem(Path.Combine(TrashFolder, "gone.txt"), null, Now, 1);
        var scanned = listing.Scan().OrderBy(item => item.Path, StringComparer.Ordinal).ToList();

        var (removed, failures) = new SmartTrash(listing).Empty(new SmartTrashPlan([scanned[0], missing, scanned[1]]));

        Assert.Equal(2, removed.Count);
        Assert.Equal(missing, Assert.Single(failures).Item1);
        Assert.False(Exists(first));
        Assert.False(Exists(second));
    }

    [Fact]
    public void Scan_AddsUpFolderSizes()
    {
        MakeFile("a.txt", Path.Combine(TrashFolder, "Album"), contents: "12345");
        MakeFile("b.txt", Path.Combine(TrashFolder, "Album", "Inner"), contents: "123");
        MakeFile("loose.txt", TrashFolder, contents: "12");

        var sizes = new FolderTrashListing(TrashFolder).Scan().ToDictionary(item => Path.GetFileName(item.Path), item => item.Size);

        Assert.Equal(8, sizes["Album"]);
        Assert.Equal(2, sizes["loose.txt"]);
    }

    [Fact]
    public void Scan_SkipsHiddenAndSystemEntries()
    {
        MakeFile("shown.txt", TrashFolder);
        var hidden = MakeFile("hidden.txt", TrashFolder);
        var system = MakeFile("system.txt", TrashFolder);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        File.SetAttributes(system, FileAttributes.System);

        var names = new FolderTrashListing(TrashFolder).Scan().Select(item => Path.GetFileName(item.Path));

        Assert.Equal(["shown.txt"], names);
    }

    [Fact]
    public void Scan_OfAMissingTrashFolder_IsEmpty()
    {
        Assert.Empty(new FolderTrashListing(TrashFolder).Scan());
    }

    [Fact]
    public void FolderTrash_Remove_RefusesAnItemOutsideItsFolder()
    {
        Directory.CreateDirectory(TrashFolder);
        var outside = MakeFile("keep.txt");
        var nested = MakeFile("deep.txt", Path.Combine(TrashFolder, "Folder"));
        var listing = new FolderTrashListing(TrashFolder);

        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(outside, null, Now, 1)));
        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(Path.Combine(TrashFolder, "..", "Inbox", "keep.txt"), null, Now, 1)));
        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(nested, null, Now, 1)));
        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(TrashFolder, null, Now, 1)));

        Assert.True(Exists(outside));
        Assert.True(Exists(nested));
        Assert.True(Directory.Exists(TrashFolder));
    }

    [Fact]
    public void FolderTrash_Remove_RefusesAnItemReachedThroughALinkedFolder()
    {
        var elsewhere = Path.Combine(Root, "Elsewhere");
        var victim = MakeFile("victim.txt", elsewhere);
        Directory.CreateDirectory(TrashFolder);
        var link = Path.Combine(TrashFolder, "link");
        Links.CreateJunction(link, elsewhere);
        var listing = new FolderTrashListing(TrashFolder);

        try
        {
            Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(Path.Combine(link, "victim.txt"), null, Now, 1)));
            Assert.True(Exists(victim));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void FolderTrash_Remove_DeletesLinksInsideAFolderButNotWhatTheyPointTo()
    {
        var outsideFolder = Path.Combine(Root, "Precious");
        var precious = MakeFile("precious.txt", outsideFolder);
        var trashedFolder = Path.Combine(TrashFolder, "Old project");
        MakeFile("junk.txt", trashedFolder);
        Links.CreateJunction(Path.Combine(trashedFolder, "link"), outsideFolder);
        var listing = new FolderTrashListing(TrashFolder);

        listing.Remove(Assert.Single(listing.Scan()));

        Assert.False(Exists(trashedFolder));
        Assert.True(File.Exists(precious), "the target of a link inside a trashed folder is never deleted");
    }

    [Fact]
    public void FolderTrash_Remove_DeletesATrashedLinkButNotItsTarget()
    {
        var outsideFolder = Path.Combine(Root, "Precious");
        var precious = MakeFile("precious.txt", outsideFolder);
        Directory.CreateDirectory(TrashFolder);
        Links.CreateJunction(Path.Combine(TrashFolder, "shortcut"), outsideFolder);
        var listing = new FolderTrashListing(TrashFolder);

        listing.Remove(new TrashItem(Path.Combine(TrashFolder, "shortcut"), null, Now, 0));

        Assert.False(Exists(Path.Combine(TrashFolder, "shortcut")));
        Assert.True(File.Exists(precious));
    }

    [Theory]
    [InlineData(BinFolder + @"\$RABC123.txt", true)]
    [InlineData(BinFolder + @"\$RABC123", true)]
    [InlineData(BinFolder + @"\$IABC123.txt", false)]
    [InlineData(BinFolder + @"\$RABC123.txt\..\..\x", false)]
    [InlineData(BinFolder + @"/$RABC123.txt", false)]
    [InlineData(BinFolder + @"\$RABC123\inner.txt", false)]
    [InlineData(@"C:\$Recycle.Bin\NotASid\$RABC123.txt", false)]
    [InlineData(@"C:\$Recycle.Bin\$RABC123.txt", false)]
    [InlineData(@"C:\Users\someone\$RABC123.txt", false)]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume3\$Recycle.Bin\S-1-5-21-1\$RABC123.txt", false)]
    public void RecycleBinItem_AcceptsOnlyAnItemDirectlyInASidFolder(string path, bool accepted)
    {
        Assert.Equal(accepted, RecycleBinPaths.ValidatedItem(path, folder => folder) is not null);
    }

    [Fact]
    public void RecycleBin_Remove_RefusesAPathOutsideTheBin()
    {
        var victim = MakeFile("victim.txt");

        Assert.ThrowsAny<Exception>(() => new RecycleBinListing().Remove(new TrashItem(victim, null, Now, 1)));
        Assert.True(Exists(victim));
    }

    [Fact]
    public void RecycleBin_Remove_RefusesTraversalOutOfTheBin()
    {
        var victim = MakeFile("victim.txt");
        var root = Path.GetPathRoot(victim)!;
        var sidFolder = $@"{root}$Recycle.Bin\S-1-5-21-1111-2222-3333-1001";
        var traversal = $@"{sidFolder}\$RABC123\..\..\..\{victim[root.Length..]}";
        Assert.True(PathTools.SamePath(traversal, victim), "the traversal path really names the victim");

        var listing = new RecycleBinListing();
        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(traversal, null, Now, 1)));
        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(traversal.Replace('\\', '/'), null, Now, 1)));
        Assert.True(Exists(victim));
    }

    [Fact]
    public void RecycleBin_Remove_RefusesAFolderThatIsNotASid()
    {
        var listing = new RecycleBinListing(folder => folder);

        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(@"C:\$Recycle.Bin\NotASid\$RABC123.txt", null, Now, 1)));
        Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(BinFolder + @"\$IABC123.txt", null, Now, 1)));
    }

    [Fact]
    public void RecycleBin_Remove_RefusesAnItemWhoseFolderIsAJunction()
    {
        // The SID folder is a junction to a folder of the person's own: after links are resolved it is no longer the bin.
        var elsewhere = Path.Combine(Root, "Elsewhere");
        var victim = MakeFile("$RABC123.txt", elsewhere);
        var junction = Path.Combine(Root, "SidJunction");
        Links.CreateJunction(junction, elsewhere);
        var listing = new RecycleBinListing(folder =>
            PathTools.Canonical(string.Equals(folder, BinFolder, StringComparison.OrdinalIgnoreCase) ? junction : folder));

        try
        {
            Assert.ThrowsAny<Exception>(() => listing.Remove(new TrashItem(BinFolder + @"\$RABC123.txt", null, Now, 1)));
            Assert.True(Exists(victim));
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    [RealRecycleBinFact]
    [Trait("Category", "RealRecycleBin")]
    public void RecycleBin_ScanFindsARecycledFileAndRemovesOnlyIt()
    {
        var name = $"tidyup-smart-trash-test-{Guid.NewGuid():N}.txt";
        var file = MakeFile(name, contents: "smart trash");
        var recycled = new SystemTrash().Trash(file);
        var listing = new RecycleBinListing();

        var scanned = listing.Scan();
        output.WriteLine($"Scanned {scanned.Count} items; recycled {file} to {recycled}");
        var mine = Assert.Single(scanned, item => PathTools.SamePath(item.Path, recycled));
        output.WriteLine($"Found {mine}");
        Assert.Equal(file, mine.OriginalPath, ignoreCase: true);
        Assert.Equal("smart trash".Length, mine.Size);
        Assert.InRange(mine.TrashedAt, DateTimeOffset.Now.AddMinutes(-5), DateTimeOffset.Now.AddMinutes(1));

        var index = UndoService.RecycleBinIndexFile(recycled)!;
        Assert.True(File.Exists(index));
        var others = scanned.Count;

        var (removed, failures) = new SmartTrash(listing).Empty(new SmartTrashPlan([mine]));

        Assert.Single(removed);
        Assert.Empty(failures);
        Assert.False(File.Exists(recycled));
        Assert.False(File.Exists(index));
        Assert.Equal(others - 1, listing.Scan().Count);
    }

    [Fact]
    public void DefaultTrashListing_InDemoMode_IsTheDemoTrashFolder()
    {
        if (!PathTools.IsDemoHome)
        {
            Assert.IsType<RecycleBinListing>(AppPaths.DefaultTrashListing());
            return;
        }

        var listing = Assert.IsType<FolderTrashListing>(AppPaths.DefaultTrashListing());
        Assert.Equal(Path.Combine(PathTools.HomeDirectory, ".Trash"), listing.Folder);
    }
}
