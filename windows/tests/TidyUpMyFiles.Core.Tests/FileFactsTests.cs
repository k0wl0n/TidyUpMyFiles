using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

public sealed class FileFactsTests : SandboxTest
{
    private static Rule MakeRule(Condition condition, params RuleAction[] actions) =>
        new("R", condition, actions.Length == 0 ? [new RuleAction.Trash()] : actions);

    [Fact]
    public void Facts_NamePartsAndKind()
    {
        var facts = new FileFacts(@"C:\tmp\Report Final.PDF");
        Assert.Equal("Report Final.PDF", facts.FileName);
        Assert.Equal("Report Final", facts.BaseName);
        Assert.Equal("PDF", facts.Extension);
        Assert.Equal(FileKind.Pdf, facts.Kind);

        var archive = new FileFacts(@"C:\tmp\backup.tar.gz");
        Assert.Equal("backup.tar", archive.BaseName);
        Assert.Equal("gz", archive.Extension);

        var hidden = new FileFacts(@"C:\tmp\.env");
        Assert.Equal(".env", hidden.BaseName);
        Assert.Equal("", hidden.Extension);

        Assert.Equal(FileKind.Folder, new FileFacts(@"C:\tmp\Stuff") { IsDirectory = true }.Kind);
    }

    [Fact]
    public void Facts_AgeReferenceDatePrefersAddedThenCreatedThenModified()
    {
        var created = new DateTimeOffset(2023, 11, 14, 0, 0, 0, TimeSpan.Zero);
        var modified = new DateTimeOffset(2024, 3, 9, 0, 0, 0, TimeSpan.Zero);
        var added = new DateTimeOffset(2024, 7, 3, 0, 0, 0, TimeSpan.Zero);
        var facts = new FileFacts(@"C:\tmp\a.pdf") { Created = created, Modified = modified, Added = added };

        Assert.Equal(added, facts.AgeReferenceDate);
        Assert.Equal(created, (facts with { Added = null }).AgeReferenceDate);
        Assert.Equal(modified, (facts with { Added = null, Created = null }).AgeReferenceDate);
    }

    [Fact]
    public void Read_SizeDatesAndKind()
    {
        var file = MakeFile("notes.txt", contents: "12345");
        var facts = FileFactsReader.Read(file);

        Assert.Equal(file, facts.Path);
        Assert.False(facts.IsDirectory);
        Assert.Equal(5, facts.Size);
        Assert.Equal(FileKind.Document, facts.Kind);
        Assert.Equal(File.GetLastWriteTimeUtc(file), facts.Modified?.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, facts.Modified?.Offset);
        Assert.False(facts.IsEmpty);
        Assert.Null(facts.TextContent);
        Assert.Null(facts.DuplicateOf);
    }

    [Fact]
    public void Read_MissingFileThrows()
    {
        Assert.Throws<FileNotFoundException>(() => FileFactsReader.Read(Path.Combine(Inbox, "gone.txt")));
    }

    [Fact]
    public void Added_FallsBackToCreationTime()
    {
        var file = MakeFile("a.pdf");
        var created = new DateTime(2024, 7, 3, 12, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(file, created);

        var facts = FileFactsReader.Read(file);
        Assert.Equal(created, facts.Created?.UtcDateTime);
        Assert.Equal(created, facts.Added?.UtcDateTime);
        Assert.Equal(created, facts.AgeReferenceDate?.UtcDateTime);
    }

    // Port of testEmptyFilesAndFolders.
    [Fact]
    public void Read_EmptyFilesAndFolders()
    {
        var blank = MakeFile("blank.txt", contents: "");
        var full = MakeFile("full.txt", contents: "x");
        var emptyFolder = Directory.CreateDirectory(Path.Combine(Inbox, "Empty Folder")).FullName;
        var hiddenOnly = Directory.CreateDirectory(Path.Combine(Inbox, "Hidden Only")).FullName;
        var hiddenFile = MakeFile("desktop.ini", hiddenOnly, "x");
        File.SetAttributes(hiddenFile, FileAttributes.Hidden);
        MakeFile("inside.txt", Path.Combine(Inbox, "Full Folder"));

        Assert.True(FileFactsReader.Read(blank).IsEmpty);
        Assert.False(FileFactsReader.Read(full).IsEmpty);
        Assert.True(FileFactsReader.Read(emptyFolder).IsEmpty);
        Assert.True(FileFactsReader.Read(hiddenOnly).IsEmpty, "hidden items don't count");
        Assert.False(FileFactsReader.Read(Path.Combine(Inbox, "Full Folder")).IsEmpty);
    }

    // Port of testFolderSizeIsOnlyAddedUpWhenARuleUsesSize.
    [Fact]
    public void FolderSize_IsOnlyAddedUpWhenARuleUsesSize()
    {
        var folder = Path.Combine(Inbox, "Big");
        MakeFile("inside.bin", folder, new string('x', 5_000));
        Assert.Equal(0, FileFactsReader.Read(folder, FactNeeds.None).Size);
        Assert.True(FileFactsReader.Read(folder, FactNeeds.FolderSize).Size >= 5_000);

        var sizeRule = MakeRule(new Condition.Size(new NumberMatch { GreaterThan = 1 }));
        var nameRule = MakeRule(new Condition.Name(new TextMatch { Contains = "x" }));
        Assert.True(FactNeeds.ForRules([sizeRule]).HasFlag(FactNeeds.FolderSize));
        Assert.False(FactNeeds.ForRules([nameRule]).HasFlag(FactNeeds.FolderSize));
        var takenRule = MakeRule(new Condition.Kind(FileKind.Image),
            new RuleAction.Move("~/P/{taken.year}", CreateFolders: true, ConflictPolicy.Rename));
        Assert.True(FactNeeds.ForRules([takenRule]).HasFlag(FactNeeds.Taken));
    }

    [Fact]
    public void FactNeeds_ForRulesLooksInsideGroupsAndSkipsDisabledRules()
    {
        var nested = MakeRule(new Condition.Any([
            new Condition.Not(new Condition.Contents(new TextMatch { Contains = "invoice" })),
            new Condition.All([new Condition.Duplicate(true), new Condition.SourceUrl(new TextMatch { Contains = "github" })]),
            new Condition.LastOpened(new DateMatch { OlderThanDays = 90 }),
        ]));
        Assert.Equal(FactNeeds.Text | FactNeeds.Duplicates | FactNeeds.SourceUrl | FactNeeds.LastOpened,
            FactNeeds.ForRules([nested]));

        var renameTaken = MakeRule(new Condition.All([]), new RuleAction.Rename("{taken:yyyy} {name}", ConflictPolicy.Rename));
        Assert.Equal(FactNeeds.Taken, FactNeeds.ForRules([renameTaken]));

        var disabled = MakeRule(new Condition.Taken(new DateMatch { OlderThanDays = 1 })) with { Enabled = false };
        Assert.Equal(FactNeeds.None, FactNeeds.ForRules([disabled]));
    }

    // Port of testPhotoTakenDateFromExif.
    [Fact]
    public void Taken_ReadsExifDateFromThePropertyStore()
    {
        var photo = TestDocuments.WriteJpeg(Path.Combine(Inbox, "holiday.jpg"));

        var taken = FileFactsReader.Read(photo).Taken;
        Assert.NotNull(taken);
        var local = taken.Value.ToLocalTime();
        Assert.Equal(2019, local.Year);
        Assert.Equal(7, local.Month);
        Assert.Equal(14, local.Day);
        Assert.Equal(TimeSpan.Zero, taken.Value.Offset);

        Assert.Null(FileFactsReader.Read(photo, FactNeeds.None).Taken);
    }

    [Fact]
    public void Taken_IsOnlyReadForImages()
    {
        var copy = TestDocuments.WriteJpeg(Path.Combine(Inbox, "holiday.bin"));
        Assert.Null(FileFactsReader.Read(copy).Taken);
        Assert.Null(FileFactsReader.Read(MakeFile("plain.png", contents: "not a png")).Taken);
    }

    [Fact]
    public void SourceUrl_ReadsZoneIdentifier()
    {
        var file = MakeFile("f.pdf");
        File.WriteAllText(file + ":Zone.Identifier",
            "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://a.example/\r\nHostUrl=https://a.example/f.pdf");

        Assert.Equal(["https://a.example/f.pdf", "https://a.example/"], FileFactsReader.Read(file).SourceUrls);
        Assert.Equal(["https://a.example/f.pdf", "https://a.example/"], FileFactsReader.Read(file, FactNeeds.None).SourceUrls);
    }

    [Fact]
    public void SourceUrl_SkipsMissingAndEmptyKeys()
    {
        var file = MakeFile("g.zip");
        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=\r\nHostUrl=https://b.example/g.zip\r\n");
        Assert.Equal(["https://b.example/g.zip"], FileFactsReader.Read(file).SourceUrls);
        Assert.Empty(FileFactsReader.Read(MakeFile("local.txt")).SourceUrls);
    }

    [Fact]
    public void LastOpened_IsReadOnlyWhenAskedFor()
    {
        var file = MakeFile("a.txt");
        Assert.Null(FileFactsReader.Read(file, FactNeeds.None).LastOpened);

        var lastOpened = FileFactsReader.Read(file, FactNeeds.LastOpened).LastOpened;
        if (FileFactsReader.LastAccessUpdatesEnabled)
        {
            Assert.Equal(File.GetLastAccessTimeUtc(file), lastOpened?.UtcDateTime);
        }
        else
        {
            Assert.Null(lastOpened);
        }
    }

    [Fact]
    public void LastOpened_IsNotChangedByReadingFacts()
    {
        var photo = TestDocuments.WriteJpeg(Path.Combine(Inbox, "holiday.jpg"));
        var copy = TestDocuments.WriteJpeg(Path.Combine(Inbox, "holiday copy.jpg"));
        var letter = TestDocuments.WriteDocx(Path.Combine(Inbox, "letter.docx"), "invoice 42");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(copy, new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(photo, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        foreach (var file in (string[])[photo, copy, letter])
        {
            File.SetLastAccessTimeUtc(file, old);
        }

        FileFactsReader.Read(photo);
        FileFactsReader.Read(letter);
        Assert.NotNull(ContentReader.Text(letter));
        Assert.NotNull(new DuplicateIndex([photo, copy, letter]).OriginalFor(copy));

        Assert.Equal(old, File.GetLastAccessTimeUtc(photo));
        Assert.Equal(old, File.GetLastAccessTimeUtc(copy));
        Assert.Equal(old, File.GetLastAccessTimeUtc(letter));
    }

    [Fact]
    public void IsEmpty_UnreadableFolderIsNotEmpty()
    {
        var folder = Path.Combine(Inbox, "Locked");
        MakeFile("inside.txt", folder);
        var user = "*" + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Icacls(folder, "/deny", $"{user}:(RD)");
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder));
            Assert.False(FileFactsReader.Read(folder, FactNeeds.None).IsEmpty);
        }
        finally
        {
            Icacls(folder, "/remove:d", user);
        }
    }

    private static void Icacls(string path, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("icacls.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(path);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"icacls {string.Join(' ', arguments)} failed: {output}");
    }
}
