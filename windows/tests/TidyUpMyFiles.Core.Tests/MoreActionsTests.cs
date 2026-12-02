using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>
/// Ports MoreActionsTests and the tag, colour, shell and open tests of ActionExecutorTests from the macOS tests,
/// plus the Windows-only checks for shortcuts, PowerShell and archive safety.
/// </summary>
public sealed class MoreActionsTests : SandboxTest
{
    private const string ShortcutsSkipped = "Shortcuts are a Mac feature; this step is skipped on Windows";

    private static readonly Condition Everything = new Condition.All([]);

    private static Rule Rule(string name, params RuleAction[] actions) => new(name, Everything, [.. actions]);

    private ExecutionOutcome RunWith(ActionExecutor executor, Rule rule, string path)
    {
        var batch = Store.BeginBatch("test", Path.GetDirectoryName(path) ?? "");
        var facts = FileFactsReader.Read(path);
        var steps = new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, facts);
        return executor.Execute(steps, facts, rule, batch);
    }

    private static string MakeZip(string path, params (string Name, string Contents)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, contents) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(contents);
        }

        return path;
    }

    private static List<string> ZipEntries(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return [.. zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal)];
    }

    // Tags and colour

    [Fact]
    public void TagsColor_AndUndoData()
    {
        var file = MakeFile("a.txt");
        FileTags.Write(file, ["Inbox"]);
        var rule = Rule("Tags", new RuleAction.AddTags(["Done"]), new RuleAction.RemoveTags(["inbox"]),
            new RuleAction.SetColor(ColorLabel.Green));

        var outcome = Run(rule, file);

        Assert.Equal([ActivityStatus.Done, ActivityStatus.Done, ActivityStatus.Done], outcome.Records.Select(record => record.Status));
        Assert.Equal(["Done"], FileTags.Read(file));
        Assert.Equal(ColorLabel.Green, FileTags.ReadColor(file));
        Assert.Equal("Done", outcome.Records[0].Message);
        Assert.Equal("green", outcome.Records[2].Message);

        Assert.Equal(UndoKind.RestoreTags, outcome.Records[0].Undo?.Kind);
        Assert.Equal(["Inbox"], outcome.Records[0].Undo!.PreviousTags!);
        Assert.Equal(["Inbox", "Done"], outcome.Records[1].Undo!.PreviousTags!);
        Assert.Equal(UndoKind.RestoreColor, outcome.Records[2].Undo?.Kind);
        Assert.Equal((int)ColorLabel.None, outcome.Records[2].Undo?.PreviousColor);
        Assert.All(outcome.Records, record => Assert.Equal(file, record.Undo?.CurrentPath));

        // Undo replays the stored values in reverse order.
        FileTags.WriteColor(file, (ColorLabel)outcome.Records[2].Undo!.PreviousColor!.Value);
        FileTags.Write(file, outcome.Records[1].Undo!.PreviousTags!);
        FileTags.Write(file, outcome.Records[0].Undo!.PreviousTags!);
        Assert.Equal(["Inbox"], FileTags.Read(file));
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(file));
    }

    [Fact]
    public void TagsAndColor_AlreadyAsWanted_AreSkipped()
    {
        var file = MakeFile("a.txt");
        FileTags.Write(file, ["Done"]);
        FileTags.WriteColor(file, ColorLabel.Red);
        var rule = Rule("Tags", new RuleAction.AddTags(["done"]), new RuleAction.RemoveTags(["Other"]),
            new RuleAction.SetColor(ColorLabel.Red), new RuleAction.Open());

        var outcome = Run(rule, file);

        Assert.Equal(["Tags already as wanted", "Tags already as wanted", "Color already red", ""],
            outcome.Records.Select(record => record.Message));
        Assert.Equal(ActivityStatus.Done, outcome.Records[3].Status);
    }

    [Fact]
    public void Tags_ThatCantBeSaved_FailWithAPlainMessage()
    {
        var file = MakeFile("a.txt");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            var outcome = Run(Rule("Tags", new RuleAction.AddTags(["Done"]), new RuleAction.SetColor(ColorLabel.Red)), file);

            var record = Assert.Single(outcome.Records);
            Assert.Equal(ActivityStatus.Failed, record.Status);
            Assert.Contains("tags", record.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(record.Undo);
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    // Open, shortcuts and scripts

    private sealed class RecordingOpener : IFileOpener
    {
        public List<string> Opened { get; } = [];

        public void Open(string path) => Opened.Add(path);
    }

    [Fact]
    public void Open_UsesTheOpener_AndHasNoUndo()
    {
        var file = MakeFile("a.txt");
        var opener = new RecordingOpener();

        var outcome = RunWith(new ActionExecutor(Store, Guard, Trash, opener, allowShellScripts: false),
            Rule("Open", new RuleAction.Open()), file);

        Assert.Equal([file], opener.Opened);
        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Done, record.Status);
        Assert.Null(record.Undo);
    }

    [Fact]
    public void Shortcut_IsSkippedOnWindows()
    {
        var file = MakeFile("a.txt");
        var rule = Rule("Shortcut", new RuleAction.RunShortcut("Does Not Exist"), new RuleAction.AddTags(["After"]));

        var outcome = RunWith(Executor(shell: true), rule, file);

        Assert.Equal(ActivityStatus.Skipped, outcome.Records[0].Status);
        Assert.Equal(ShortcutsSkipped, outcome.Records[0].Message);
        Assert.Null(outcome.Records[0].Undo);
        Assert.Equal(ActivityStatus.Done, outcome.Records[1].Status);
    }

    [Fact]
    public void Shell_Off_IsSkipped()
    {
        var file = MakeFile("a.txt");
        var rule = Rule("Script", new RuleAction.Shell("Set-Content -Path \"$env:TIDYUP_FILE.seen\" -Value ok"));

        var outcome = Run(rule, file);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Skipped, record.Status);
        Assert.Equal("Shell scripts are turned off in General settings", record.Message);
        Assert.False(File.Exists(file + ".seen"));
    }

    [Fact]
    public void Shell_On_SeesTidyupFileVariable()
    {
        var file = MakeFile("a b's file.txt");
        var rule = Rule("Script", new RuleAction.Shell("Set-Content -Path \"$env:TIDYUP_FILE.seen\" -Value ok\nWrite-Output 'done'"));

        var outcome = RunWith(Executor(shell: true), rule, file);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Done, record.Status);
        Assert.Equal("done", record.Message);
        Assert.Null(record.Undo);
        Assert.Equal("ok", Read(file + ".seen")?.Trim());
        Assert.Null(Environment.GetEnvironmentVariable("TIDYUP_FILE"));
    }

    [Fact]
    public void Shell_NonZeroExit_FailsWithTheOutput()
    {
        var file = MakeFile("a.txt");
        var rule = Rule("Script", new RuleAction.Shell("Write-Output 'something broke'; exit 3"), new RuleAction.AddTags(["After"]));

        var outcome = RunWith(Executor(shell: true), rule, file);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Equal("Script exited with 3: something broke", record.Message);
    }

    [Fact]
    public void PowerShellRunner_StopsAScriptThatRunsTooLong()
    {
        var file = MakeFile("a.txt");

        var error = Assert.Throws<ExecutionException>(() =>
            PowerShellRunner.Run("Start-Sleep -Seconds 60", file, TimeSpan.FromSeconds(3)));

        Assert.Contains("stopped after 3 seconds", error.Message, StringComparison.Ordinal);
    }

    // Shortcuts (.lnk)

    [Fact]
    public void Alias_CreatesLnkPointingAtFile()
    {
        var file = MakeFile("plan.pdf");
        var folder = Path.Combine(Root, "Shortcuts");

        var outcome = Run(Rule("Alias", new RuleAction.MakeAlias(folder)), file);

        var link = Path.Combine(folder, "plan.pdf alias.lnk");
        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Done, record.Status);
        Assert.True(File.Exists(link));
        Assert.Equal(file, ShellLinks.Target(link), ignoreCase: true);
        Assert.Equal(UndoKind.TrashCopy, record.Undo?.Kind);
        Assert.Equal(file, record.Undo?.OriginalPath);
        Assert.Equal(link, record.Undo?.CurrentPath);
        Assert.Equal([link], outcome.ProducedPaths);
        Assert.Equal(file, outcome.FinalPath);
    }

    [Fact]
    public void Alias_NameTaken_GetsANumber()
    {
        var file = MakeFile("plan.pdf");
        var folder = Path.Combine(Root, "Shortcuts");
        var existing = MakeFile("plan.pdf alias.lnk", folder, "not a link");

        var outcome = Run(Rule("Alias", new RuleAction.MakeAlias(folder)), file);

        var link = Path.Combine(folder, "plan.pdf alias 2.lnk");
        Assert.Equal(ActivityStatus.Done, outcome.Records[0].Status);
        Assert.Equal("not a link", Read(existing));
        Assert.Equal(file, ShellLinks.Target(link), ignoreCase: true);
    }

    // Zip

    [Fact]
    public void Archive_File_ZipsBesideIt_AndUndoData()
    {
        var file = MakeFile("notes.txt", contents: "inside");

        var outcome = Run(Rule("Zip", new RuleAction.Archive("", ConflictPolicy.Rename)), file);

        var zip = Path.Combine(Inbox, "notes.txt.zip");
        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Done, record.Status);
        Assert.Equal(["notes.txt"], ZipEntries(zip));
        Assert.True(File.Exists(file), "the original stays");
        Assert.Equal(UndoKind.TrashCopy, record.Undo?.Kind);
        Assert.Equal(file, record.Undo?.OriginalPath);
        Assert.Equal(zip, record.Undo?.CurrentPath);
        Assert.Equal([zip], outcome.ProducedPaths);
        Assert.Equal(["notes.txt", "notes.txt.zip"], Directory.GetFiles(Inbox).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Archive_Folder_KeepsTheTopFolder_AndLeavesLinksOut()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", folder, "a");
        MakeFile("b.txt", Path.Combine(folder, "sub"), "b");
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        var elsewhere = Path.Combine(Root, "Elsewhere");
        MakeFile("secret.txt", elsewhere, "secret");
        var loop = Path.Combine(folder, "Loop");
        Links.CreateJunction(loop, elsewhere);
        try
        {
            var outcome = Run(Rule("Zip", new RuleAction.Archive(Path.Combine(Root, "Zips"), ConflictPolicy.Rename)), folder);

            var zip = Path.Combine(Root, "Zips", "Project.zip");
            var record = Assert.Single(outcome.Records);
            Assert.Equal(ActivityStatus.Done, record.Status);
            Assert.Equal(["Project/a.txt", "Project/empty/", "Project/sub/b.txt"], ZipEntries(zip));
            Assert.Contains("Loop", record.Message, StringComparison.Ordinal);
        }
        finally
        {
            // Removes only the link; the folder it points to stays.
            Directory.Delete(loop);
        }
    }

    [Fact]
    public void Archive_NameTaken_FollowsTheConflictPolicy()
    {
        var file = MakeFile("a.txt");
        var existing = MakeFile("a.txt.zip", contents: "old");

        var skipped = Run(Rule("Zip", new RuleAction.Archive("", ConflictPolicy.Skip)), file);
        Assert.Equal(ActivityStatus.Skipped, skipped.Records[0].Status);
        Assert.Equal("a.txt.zip already exists", skipped.Records[0].Message);

        var renamed = Run(Rule("Zip", new RuleAction.Archive("", ConflictPolicy.Rename)), file);
        Assert.Equal(Path.Combine(Inbox, "a.txt 2.zip"), renamed.Records[0].TargetPath);
        Assert.Equal("old", Read(existing));
    }

    [Fact]
    public void Archive_ThatFails_LeavesNothingAtTheTarget()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", folder, "a");
        var locked = MakeFile("z.txt", folder, "z");
        ExecutionOutcome outcome;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            outcome = Run(Rule("Zip", new RuleAction.Archive(Path.Combine(Root, "Zips"), ConflictPolicy.Rename)), folder);
        }

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Root, "Zips")));
        Assert.Single(Directory.GetFiles(Trash.Folder));
        Assert.Contains("Recycle Bin", record.Message, StringComparison.Ordinal);
    }

    // Unzip

    [Fact]
    public void Extract_Zip_IntoItsOwnFolder_AndUndoData()
    {
        var pack = Path.Combine(Root, "Pack");
        MakeFile("readme.txt", pack, "inside");
        var zip = Path.Combine(Inbox, "Pack.zip");
        ZipFile.CreateFromDirectory(pack, zip, CompressionLevel.Optimal, includeBaseDirectory: true);

        var outcome = Run(new Rule("Unzip", new Condition.Kind(FileKind.Archive), [new RuleAction.Extract("", ConflictPolicy.Rename)]), zip);

        var folder = Path.Combine(Inbox, "Pack");
        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Done, record.Status);
        Assert.Equal("inside", Read(Path.Combine(folder, "Pack", "readme.txt")));
        Assert.True(File.Exists(zip), "the archive stays");
        Assert.Equal(UndoKind.TrashCopy, record.Undo?.Kind);
        Assert.Equal(zip, record.Undo?.OriginalPath);
        Assert.Equal(folder, record.Undo?.CurrentPath);
        Assert.Equal([folder], outcome.ProducedPaths);
    }

    [Fact]
    public void Extract_FolderNameTaken_GetsANumber()
    {
        var zip = MakeZip(Path.Combine(Inbox, "Pack.zip"), ("a.txt", "new"));
        var existing = MakeFile("a.txt", Path.Combine(Inbox, "Pack"), "old");

        var outcome = Run(Rule("Unzip", new RuleAction.Extract("", ConflictPolicy.Rename)), zip);

        Assert.Equal(ActivityStatus.Done, outcome.Records[0].Status);
        Assert.Equal("old", Read(existing));
        Assert.Equal("new", Read(Path.Combine(Inbox, "Pack 2", "a.txt")));
    }

    [Theory]
    [InlineData("data.tar.gz")]
    [InlineData("data.tgz")]
    [InlineData("data.tar")]
    public void Extract_Tar(string name)
    {
        var folder = Path.Combine(Root, "Data");
        MakeFile("a.csv", folder, "1,2");
        var tarball = Path.Combine(Inbox, name);
        using (var output = File.Create(tarball))
        using (Stream packed = name.EndsWith(".tar", StringComparison.Ordinal) ? output : new GZipStream(output, CompressionLevel.Optimal))
        {
            TarFile.CreateFromDirectory(folder, packed, includeBaseDirectory: false);
        }

        var outcome = Run(Rule("Unpack", new RuleAction.Extract("Unpacked", ConflictPolicy.Rename)), tarball);

        Assert.Equal(ActivityStatus.Done, outcome.Records[0].Status);
        Assert.Equal("1,2", Read(Path.Combine(Inbox, "Unpacked", "data", "a.csv")));
    }

    [Theory]
    [InlineData("old.7z")]
    [InlineData("old.rar")]
    [InlineData("old.tar.bz2")]
    [InlineData("old.tar.xz")]
    public void Extract_UnsupportedFormats_AreSkipped(string name)
    {
        var file = MakeFile(name, contents: "not really");

        var outcome = Run(Rule("Unpack", new RuleAction.Extract("Unpacked", ConflictPolicy.Rename), new RuleAction.AddTags(["After"])), file);

        Assert.Equal(ActivityStatus.Skipped, outcome.Records[0].Status);
        Assert.Contains("can be extracted", outcome.Records[0].Message, StringComparison.Ordinal);
        Assert.Equal(ActivityStatus.Done, outcome.Records[1].Status);
        Assert.False(Directory.Exists(Path.Combine(Inbox, "Unpacked")));
    }

    [Theory]
    [InlineData(@"..\evil.txt")]
    [InlineData("../evil.txt")]
    [InlineData("ok/../../evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData(@"\evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:evil.txt")]
    [InlineData("good.txt:hidden")]
    [InlineData("CON")]
    [InlineData("sub/nul.txt")]
    [InlineData("COM1.log")]
    [InlineData(".. /evil.txt")]
    public void Extract_RefusesEntriesOutsideDestination(string entry)
    {
        var zip = MakeZip(Path.Combine(Inbox, "bad.zip"), ("fine.txt", "fine"), (entry, "evil"));

        var outcome = Run(Rule("Unzip", new RuleAction.Extract("", ConflictPolicy.Rename)), zip);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("unsafe", record.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Inbox, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(Root, "evil.txt")));
        Assert.False(Directory.Exists(Path.Combine(Inbox, "bad")), "nothing is left in the destination");
        Assert.Equal(["bad.zip"], Directory.GetFileSystemEntries(Inbox).Select(Path.GetFileName));
    }

    [Fact]
    public void Extract_TarEntryOutsideDestination_StopsAndRecyclesThePartialFolder()
    {
        var tarball = Path.Combine(Inbox, "bad.tar");
        using (var output = File.Create(tarball))
        using (var writer = new TarWriter(output, TarEntryFormat.Pax))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "fine.txt") { DataStream = new MemoryStream("fine"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "../evil.txt") { DataStream = new MemoryStream("evil"u8.ToArray()) });
        }

        var outcome = Run(Rule("Unpack", new RuleAction.Extract("", ConflictPolicy.Rename)), tarball);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.False(File.Exists(Path.Combine(Root, "evil.txt")));
        Assert.False(Directory.Exists(Path.Combine(Inbox, "bad")));
        Assert.Equal("fine", Read(Path.Combine(Trash.Folder, "bad", "fine.txt")));
        Assert.Null(record.Undo);
    }

    [Fact]
    public void Extract_TarLinks_AreSkippedWithANote()
    {
        var tarball = Path.Combine(Inbox, "links.tar");
        using (var output = File.Create(tarball))
        using (var writer = new TarWriter(output, TarEntryFormat.Pax))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "real.txt") { DataStream = new MemoryStream("real"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "windows") { LinkName = @"C:\Windows" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "hard.txt") { LinkName = "real.txt" });
        }

        var outcome = Run(Rule("Unpack", new RuleAction.Extract("", ConflictPolicy.Rename)), tarball);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Done, record.Status);
        var folder = Path.Combine(Inbox, "links");
        Assert.Equal(["real.txt"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
        Assert.Contains("windows", record.Message, StringComparison.Ordinal);
        Assert.Contains("hard.txt", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Extract_OverTheSizeLimit_StopsAndRecyclesThePartialFolder()
    {
        var zip = MakeZip(Path.Combine(Inbox, "big.zip"), ("a.txt", new string('a', 600)), ("b.txt", new string('b', 600)));
        var executor = new ActionExecutor(Store, Guard, Trash, new NoOpener(), allowShellScripts: false)
        {
            ExtractLimitsFor = _ => new ExtractLimits(MaxBytes: 1000, MaxEntries: 100),
        };

        var outcome = RunWith(executor, Rule("Unzip", new RuleAction.Extract("", ConflictPolicy.Rename)), zip);

        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("more than", record.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Inbox, "big")));
        Assert.True(File.Exists(zip));
    }

    [Fact]
    public void Extract_OverTheEntryLimit_Fails()
    {
        var zip = MakeZip(Path.Combine(Inbox, "many.zip"), ("a.txt", "a"), ("b.txt", "b"), ("c.txt", "c"));
        var executor = new ActionExecutor(Store, Guard, Trash, new NoOpener(), allowShellScripts: false)
        {
            ExtractLimitsFor = _ => new ExtractLimits(MaxBytes: 1_000_000, MaxEntries: 2),
        };

        var outcome = RunWith(executor, Rule("Unzip", new RuleAction.Extract("", ConflictPolicy.Rename)), zip);

        Assert.Equal(ActivityStatus.Failed, Assert.Single(outcome.Records).Status);
        Assert.False(Directory.Exists(Path.Combine(Inbox, "many")));
    }

    [Fact]
    public void ExtractLimits_GrowWithTheArchiveUpToACeiling()
    {
        Assert.Equal(100_000, ExtractLimits.For(10).MaxEntries);
        Assert.Equal(1L << 30, ExtractLimits.For(10).MaxBytes);
        Assert.Equal(100L * 50_000_000, ExtractLimits.For(50_000_000).MaxBytes);
        Assert.Equal(ExtractLimits.MaxBytesCeiling, ExtractLimits.For(1L << 30).MaxBytes);
    }

    // Scripts must never hold up the run for longer than their time limit.

    [Fact]
    public void PowerShellRunner_DoesNotWaitForAppsTheScriptLeftRunning()
    {
        var file = MakeFile("a.txt");
        var watch = Stopwatch.StartNew();

        var (exitCode, _) = PowerShellRunner.Run(
            // The background apps start in another folder, so they don't keep the sandbox in use after the test.
            "Set-Location $env:SystemRoot\ncmd /c start /b ping -n 15 127.0.0.1\nStart-Process -NoNewWindow ping -ArgumentList '-n','15','127.0.0.1'\nWrite-Output started",
            file, TimeSpan.FromSeconds(30));

        Assert.Equal(0, exitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }

    [Fact]
    public void PowerShellRunner_TimeoutStopsTheScriptAndWhatItStarted()
    {
        var file = MakeFile("a.txt");
        var marker = Path.Combine(Root, "late.txt");
        var script = "Start-Process -NoNewWindow powershell -ArgumentList '-NoProfile','-Command',"
            + $"'Start-Sleep 5; Set-Content -Path ''{marker}'' -Value late'\nStart-Sleep 60";
        var watch = Stopwatch.StartNew();

        Assert.Throws<ExecutionException>(() => PowerShellRunner.Run(script, file, TimeSpan.FromSeconds(2)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"took {watch.Elapsed}");
        Thread.Sleep(TimeSpan.FromSeconds(9) - watch.Elapsed);
        Assert.False(File.Exists(marker), "the background app the script started was stopped too");
    }

    [Fact]
    public void Shell_TooLong_IsFailedWithinTheTimeout()
    {
        var file = MakeFile("a.txt");
        var executor = new ActionExecutor(Store, Guard, Trash, new NoOpener(), allowShellScripts: true)
        {
            ScriptTimeout = TimeSpan.FromSeconds(2),
        };
        var watch = Stopwatch.StartNew();

        var outcome = RunWith(executor, Rule("Script", new RuleAction.Shell("cmd /c start /b ping -n 30 127.0.0.1\nStart-Sleep 60")), file);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"took {watch.Elapsed}");
        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Contains("stopped after 2 seconds", record.Message, StringComparison.Ordinal);
    }

    // Something that appears at the target while a step runs is never merged into or sent to the Recycle Bin.

    private ExecutionOutcome RunWhileSomeoneTakesTheTarget(Rule rule, string path, Action<string> takeTarget) =>
        RunWith(new ActionExecutor(Store, Guard, Trash, new NoOpener(), allowShellScripts: false) { AfterResolve = takeTarget },
            rule, path);

    private void AssertLeftAlone(ExecutionOutcome outcome)
    {
        var record = Assert.Single(outcome.Records);
        Assert.Equal(ActivityStatus.Failed, record.Status);
        Assert.Null(record.Undo);
        Assert.Contains("left alone", record.Message, StringComparison.Ordinal);

        // Only the step's own unfinished temporary file may go to the Recycle Bin, never the item that took the name.
        var recycled = Directory.Exists(Trash.Folder) ? Directory.GetFileSystemEntries(Trash.Folder) : [];
        Assert.All(recycled, path => Assert.StartsWith("~tidyup-", Path.GetFileName(path), StringComparison.Ordinal));
    }

    [Fact]
    public void Extract_TargetTakenAfterResolve_IsLeftAlone()
    {
        var zip = MakeZip(Path.Combine(Inbox, "Pack.zip"), ("a.txt", "ours"));

        var outcome = RunWhileSomeoneTakesTheTarget(Rule("Unzip", new RuleAction.Extract("", ConflictPolicy.Rename)), zip,
            target => MakeFile("theirs.txt", target, "theirs"));

        AssertLeftAlone(outcome);
        var folder = Path.Combine(Inbox, "Pack");
        Assert.Equal(["theirs.txt"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Alias_TargetTakenAfterResolve_IsLeftAlone()
    {
        var file = MakeFile("plan.pdf");
        var folder = Path.Combine(Root, "Shortcuts");

        var outcome = RunWhileSomeoneTakesTheTarget(Rule("Alias", new RuleAction.MakeAlias(folder)), file,
            target => File.WriteAllText(target, "theirs"));

        AssertLeftAlone(outcome);
        Assert.Equal("theirs", Read(Path.Combine(folder, "plan.pdf alias.lnk")));
    }

    [Fact]
    public void Archive_TargetTakenAfterResolve_IsLeftAlone()
    {
        var file = MakeFile("notes.txt");

        var outcome = RunWhileSomeoneTakesTheTarget(Rule("Zip", new RuleAction.Archive("", ConflictPolicy.Rename)), file,
            target => File.WriteAllText(target, "theirs"));

        AssertLeftAlone(outcome);
        Assert.Equal("theirs", Read(Path.Combine(Inbox, "notes.txt.zip")));
        Assert.Equal(["notes.txt", "notes.txt.zip"], Directory.GetFiles(Inbox).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CopyFolder_TargetTakenAfterResolve_IsNotMergedInto()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", folder, "ours");
        var backup = Path.Combine(Root, "Backup");

        var outcome = RunWhileSomeoneTakesTheTarget(
            Rule("Backup", new RuleAction.Copy(backup, CreateFolders: true, ConflictPolicy.Rename)), folder,
            target => MakeFile("theirs.txt", target, "theirs"));

        AssertLeftAlone(outcome);
        Assert.Equal(["theirs.txt"], Directory.GetFileSystemEntries(Path.Combine(backup, "Project")).Select(Path.GetFileName));
    }

    [Fact]
    public void CopyFile_TargetTakenAfterResolve_IsLeftAlone()
    {
        var file = MakeFile("a.txt", contents: "ours");
        var backup = Path.Combine(Root, "Backup");

        var outcome = RunWhileSomeoneTakesTheTarget(
            Rule("Backup", new RuleAction.Copy(backup, CreateFolders: true, ConflictPolicy.Rename)), file,
            target => File.WriteAllText(target, "theirs"));

        AssertLeftAlone(outcome);
        Assert.Equal("theirs", Read(Path.Combine(backup, "a.txt")));
    }

    // Only real links are left out of a zip; other reparse points (OneDrive placeholders, dedup) are ordinary items.

    [Fact]
    public void Archiver_IsLink_OnlyForSymbolicLinksAndJunctions()
    {
        var file = MakeFile("a.txt");
        var folder = Path.Combine(Inbox, "Folder");
        Directory.CreateDirectory(folder);
        var junction = Path.Combine(Inbox, "Junction");
        Links.CreateJunction(junction, folder);
        try
        {
            Assert.False(Archiver.IsLink(new FileInfo(file)));
            Assert.False(Archiver.IsLink(new DirectoryInfo(folder)));
            Assert.True(Archiver.IsLink(new DirectoryInfo(junction)));
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    [Fact]
    public void Alias_FolderTakesTheNameAfterResolve_IsLeftAlone()
    {
        var file = MakeFile("plan.pdf");
        var folder = Path.Combine(Root, "Shortcuts");

        var outcome = RunWhileSomeoneTakesTheTarget(Rule("Alias", new RuleAction.MakeAlias(folder)), file,
            target => MakeFile("theirs.txt", target, "theirs"));

        AssertLeftAlone(outcome);
        Assert.Equal("theirs", Read(Path.Combine(folder, "plan.pdf alias.lnk", "theirs.txt")));
    }

    // Steps that create folders keep working past the old 260-character limit.

    private string LongFolder()
    {
        var destination = Root;
        while (destination.Length <= 450)
        {
            destination = Path.Combine(destination, new string('d', 40));
        }

        return destination;
    }

    [Fact]
    public void CopyFolder_IntoALongPath_IsDone()
    {
        var folder = Path.Combine(Inbox, "Project");
        MakeFile("a.txt", Path.Combine(folder, "sub"), "a");
        var destination = LongFolder();

        var outcome = Run(Rule("Backup", new RuleAction.Copy(destination, CreateFolders: true, ConflictPolicy.Rename)), folder);

        Assert.Equal(ActivityStatus.Done, Assert.Single(outcome.Records).Status);
        Assert.Equal("a", Read(Path.Combine(destination, "Project", "sub", "a.txt")));
    }

    [Fact]
    public void Extract_IntoALongPath_IsDone()
    {
        var zip = MakeZip(Path.Combine(Inbox, "Pack.zip"), ("sub/a.txt", "a"));
        var destination = LongFolder();

        var outcome = Run(Rule("Unzip", new RuleAction.Extract(destination, ConflictPolicy.Rename)), zip);

        Assert.Equal(ActivityStatus.Done, Assert.Single(outcome.Records).Status);
        Assert.Equal("a", Read(Path.Combine(destination, "Pack", "sub", "a.txt")));
    }
}
