using System.Diagnostics;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Watch;

namespace TidyUpMyFiles.Core.Tests;

public sealed class WatcherTests : SandboxTest
{
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(8);

    private readonly List<IDisposable> cleanup = [];

    private (Organizer Organizer, WatchedFolder Folder) MakeOrganizer(Rule rule, double stableSeconds = 0.2)
    {
        var folder = new WatchedFolder(Inbox, Rules: [rule]);
        var organizer = new Organizer(new RulesConfig(Folders: [folder]), new AppSettings { StableSeconds = stableSeconds },
            Store, Trash, new NoOpener(), Guard);
        return (organizer, folder);
    }

    private WatchService StartService(Organizer organizer, Action<ProcessResult>? onChange = null)
    {
        var service = new WatchService(organizer, onChange ?? (_ => { }));
        cleanup.Add(new Disposer(service.Stop));
        service.Restart();
        return service;
    }

    private static Rule MoveEverythingTo(string destination) =>
        new("All", new Condition.All([]), [new RuleAction.Move(destination, true, ConflictPolicy.Rename)], Mode: RuleMode.Live);

    private static bool WaitUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < PollTimeout)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return condition();
    }

    private static void Pause(double seconds) => Thread.Sleep(TimeSpan.FromSeconds(seconds));

    private static string Canonical(string path) => PathTools.Canonical(path);

    /// <summary>Collects what a watcher reports, safe to read from the test thread.</summary>
    private sealed class Collected
    {
        private readonly List<string> items = [];

        public void Add(IReadOnlyDictionary<string, IReadOnlyList<string>> batch)
        {
            lock (items)
            {
                items.AddRange(batch.Values.SelectMany(paths => paths));
            }
        }

        public bool Contains(string path)
        {
            lock (items)
            {
                return items.Contains(Canonical(path));
            }
        }
    }

    [Fact]
    public void NewScreenshot_IsMovedWithinThreeSeconds()
    {
        var output = Path.Combine(Root, "Screenshots");
        var rule = new Rule("Screenshot", new Condition.Name(new TextMatch { StartsWith = "Screenshot" }),
            [new RuleAction.Move(output, true, ConflictPolicy.Rename)], Mode: RuleMode.Live);
        var (organizer, _) = MakeOrganizer(rule, stableSeconds: 2);
        StartService(organizer);
        Pause(0.3);

        var started = Stopwatch.StartNew();
        MakeFile("Screenshot 2026-11-24 10.00.00.png");

        Assert.True(WaitUntil(() => Exists(Path.Combine(output, "Screenshot 2026-11-24 10.00.00.png"))));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(3), started.Elapsed.ToString());
    }

    [Fact]
    public void DownloadsInProgress_AreLeftAlone()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        StartService(organizer);
        Pause(0.3);

        var chrome = MakeFile("movie.mp4.crdownload");
        var placeholder = MakeFile("archive.zip", contents: "");
        var partial = MakeFile("archive.zip.part");
        Pause(1.5);
        Assert.True(Exists(chrome));
        Assert.True(Exists(placeholder), "final name is untouched while its .part sibling exists");

        File.Delete(placeholder);
        File.Move(partial, placeholder);
        Assert.True(WaitUntil(() => Exists(Path.Combine(Root, "Out", "archive.zip"))));
    }

    [Fact]
    public void EdgePartialDownload_IsIgnored()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        StartService(organizer);
        Pause(0.3);

        var partial = MakeFile("x.pdf.partial");
        var final = MakeFile("x.pdf");
        Pause(1.5);

        Assert.True(Exists(partial));
        Assert.True(Exists(final), "x.pdf waits while its .partial sibling exists");
    }

    [Fact]
    public void IgnoredNames()
    {
        foreach (var name in new[] { ".DS_Store", "a.tmp", "a.TEMP", "a.part", "a.crdownload", "a.download", "a.partial", "Thumbs.db" })
        {
            Assert.True(PartialFiles.ShouldIgnore(Path.Combine(Root, name)), name);
        }

        Assert.False(PartialFiles.ShouldIgnore(Path.Combine(Root, "report.pdf")));
    }

    [Fact]
    public void GrowingFile_WaitsUntilStable()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")), stableSeconds: 0.6);
        StartService(organizer);
        Pause(0.3);

        var file = MakeFile("big.bin", contents: "x");
        using (var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            for (var step = 0; step < 6; step++)
            {
                Pause(0.25);
                stream.Write(new byte[1000]);
                stream.Flush();
                Assert.True(Exists(file), "still being written");
            }
        }

        Assert.True(WaitUntil(() => Exists(Path.Combine(Root, "Out", "big.bin"))));
    }

    [Fact]
    public void FileLockedByAnotherProgram_WaitsUntilReleased()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        StartService(organizer);
        Pause(0.3);

        var file = MakeFile("locked.bin");
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Pause(1);
            Assert.True(Exists(file), "locked file is left alone");
        }

        Assert.True(WaitUntil(() => Exists(Path.Combine(Root, "Out", "locked.bin"))));
    }

    [Fact]
    public void PreviewRules_OnlyProducePreviews()
    {
        var rule = new Rule("PDF", new Condition.Kind(FileKind.Pdf), [new RuleAction.Move("PDF", true, ConflictPolicy.Rename)],
            Mode: RuleMode.Preview);
        var (organizer, folder) = MakeOrganizer(rule);
        var file = MakeFile("a.pdf");

        var result = organizer.RunNow(folder);
        Assert.Empty(result.Records);
        Assert.Single(result.Previews);
        Assert.EndsWith(Path.Combine("Inbox", "PDF", "a.pdf"), result.Previews[0].Summary);
        Assert.True(Exists(file));

        var approved = organizer.Approve(result.Previews);
        Assert.Equal([ActivityStatus.Done], approved.Records.Select(record => record.Status));
        Assert.True(Exists(Path.Combine(Inbox, "PDF", "a.pdf")));
    }

    [Fact]
    public void BufferOverflow_TriggersRescan()
    {
        var existing = MakeFile("before.txt");
        var collected = new Collected();
        using var watcher = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(0.2), collected.Add);
        watcher.Start();

        watcher.RaiseErrorForTests(Inbox);

        Assert.True(WaitUntil(() => collected.Contains(existing)));
    }

    [Fact]
    public void Subfolders_AreWatchedOnlyWhenAllowed()
    {
        var shallow = new Collected();
        var deep = new Collected();
        var nested = Path.Combine(Inbox, "Sub");
        Directory.CreateDirectory(nested);
        var deepRoot = Path.Combine(Root, "Deep");
        Directory.CreateDirectory(Path.Combine(deepRoot, "Sub"));
        using var watcher = new FolderWatcher([new WatchRoot(Inbox, false), new WatchRoot(deepRoot, true)],
            TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(0.2), batch =>
            {
                foreach (var (root, items) in batch)
                {
                    var target = PathTools.SamePath(root, deepRoot) ? deep : shallow;
                    target.Add(new Dictionary<string, IReadOnlyList<string>> { [root] = items });
                }
            });
        watcher.Start();

        var shallowInner = MakeFile("inner.txt", nested);
        var deepInner = MakeFile("inner.txt", Path.Combine(deepRoot, "Sub"));
        var top = MakeFile("top.txt");

        Assert.True(WaitUntil(() => deep.Contains(deepInner) && shallow.Contains(top)));
        Assert.False(shallow.Contains(shallowInner));
    }

    [Fact]
    public void IgnoredPaths_AreNotReported()
    {
        var collected = new Collected();
        using var watcher = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(0.2), collected.Add);
        watcher.Start();
        var ours = Path.Combine(Inbox, "ours.txt");
        watcher.Ignore([ours]);

        MakeFile("ours.txt");
        var theirs = MakeFile("theirs.txt");

        Assert.True(WaitUntil(() => collected.Contains(theirs)));
        Assert.False(collected.Contains(ours));
    }

    [Fact]
    public void Ignore_ExpiresAfterTheWindow()
    {
        var collected = new Collected();
        using var watcher = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(0.2), collected.Add);
        watcher.Start();
        var ours = Path.Combine(Inbox, "ours.txt");
        watcher.Ignore([ours], TimeSpan.FromMilliseconds(100));
        Pause(0.25);

        MakeFile("ours.txt");

        Assert.True(WaitUntil(() => collected.Contains(ours)));
    }

    [Fact]
    public void StopAndDispose_AreIdempotent_AndStopReporting()
    {
        var reports = 0;
        var watcher = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(0.2), _ => Interlocked.Increment(ref reports));
        watcher.Start();
        watcher.Stop();
        watcher.Stop();
        watcher.Dispose();
        watcher.Dispose();

        MakeFile("late.txt");
        Pause(0.6);

        Assert.Equal(0, Volatile.Read(ref reports));
    }

    [Fact]
    public void WatchService_ReportsResultsAndIgnoresItsOwnOutput()
    {
        var results = new List<ProcessResult>();
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Inbox, "Sorted")));
        var service = StartService(organizer, result =>
        {
            lock (results)
            {
                results.Add(result);
            }
        });
        Assert.True(service.IsRunning);
        Pause(0.3);

        MakeFile("one.txt");
        Assert.True(WaitUntil(() => Exists(Path.Combine(Inbox, "Sorted", "one.txt"))));
        Pause(1);

        lock (results)
        {
            Assert.Single(results.SelectMany(result => result.Records), record => record.Status == ActivityStatus.Done);
        }

        Assert.Equal(["one.txt"], Directory.GetFiles(Path.Combine(Inbox, "Sorted")).Select(Path.GetFileName));
        service.Stop();
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void WatchService_WhenPaused_DoesNotRun()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        organizer.Settings = organizer.Settings with { Paused = true };
        var service = StartService(organizer);

        Assert.False(service.IsRunning);
        Assert.Empty(service.RescanAll());
    }

    [Fact]
    public void RescanTimer_RunsFoldersPeriodically()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        var service = new WatchService(organizer, _ => { }) { RescanIntervalOverride = TimeSpan.FromMilliseconds(200) };
        cleanup.Add(new Disposer(service.Stop));
        MakeFile("old.txt");

        service.Restart();

        Assert.True(WaitUntil(() => Exists(Path.Combine(Root, "Out", "old.txt"))));
    }

    [Fact]
    public void RescanAll_RunsEveryEnabledFolder()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        var service = new WatchService(organizer, _ => { });
        MakeFile("a.txt");

        var results = service.RescanAll();

        Assert.Single(results);
        Assert.True(Exists(Path.Combine(Root, "Out", "a.txt")));
    }

    [Fact]
    public void Watcher_SurvivesSymlinkLoop()
    {
        var collected = new Collected();
        using var watcher = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(0.2), collected.Add);
        watcher.Start();
        var first = Path.Combine(Inbox, "loop-a");
        var second = Path.Combine(Inbox, "loop-b");
        try
        {
            File.CreateSymbolicLink(first, second);
            File.CreateSymbolicLink(second, first);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Assert.Fail("This machine must be able to create symbolic links (enable Developer Mode): " + error.Message);
        }

        Pause(0.5);
        var normal = MakeFile("normal.txt");

        Assert.True(WaitUntil(() => collected.Contains(normal)));
    }

    [Fact]
    public void RescanTimer_SurvivesAThrowingOnChange()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        var service = new WatchService(organizer, _ => throw new InvalidOperationException("handler failed"))
        {
            RescanIntervalOverride = TimeSpan.FromMilliseconds(150),
        };
        cleanup.Add(new Disposer(service.Stop));
        MakeFile("first.txt");
        service.Restart();
        Assert.True(WaitUntil(() => Exists(Path.Combine(Root, "Out", "first.txt"))));

        MakeFile("second.txt");

        Assert.True(WaitUntil(() => Exists(Path.Combine(Root, "Out", "second.txt"))), "the timer keeps running after a failure");
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("restart")]
    public void StopOrRestart_WhileOnChangeIsBlocked_DoesNotDeadlock(string action)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        var service = StartService(organizer, _ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        });
        Pause(0.3);
        MakeFile("busy.txt");
        Assert.True(entered.Wait(PollTimeout), "onChange started");

        var call = new Thread(() =>
        {
            if (action == "stop")
            {
                service.Stop();
            }
            else
            {
                service.Restart();
            }
        })
        {
            IsBackground = true,
        };
        call.Start();
        var finished = call.Join(TimeSpan.FromSeconds(3));
        release.Set();

        Assert.True(finished, action + " must not wait for onChange");
    }

    [Fact]
    public void OnChange_CanRestartTheServiceItself()
    {
        using var restarted = new ManualResetEventSlim();
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        WatchService? service = null;
        service = StartService(organizer, _ =>
        {
            service!.Restart();
            restarted.Set();
        });
        Pause(0.3);

        MakeFile("again.txt");

        Assert.True(restarted.Wait(PollTimeout));
        Assert.True(service.IsRunning);
    }

    [Fact]
    public void ProbeNeverBlocksAnotherProgram_AndPollingBacksOffForLockedFiles()
    {
        using var watcher = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(0.1), _ => { });
        watcher.Start();
        var file = Path.Combine(Inbox, "held.log");
        using (var held = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(WaitUntil(() => watcher.BackoffMillisecondsForTests(file) is > 200), "polling backs off");
        }

        // Another program opening the file for writing while the watcher polls must never get a sharing violation.
        File.WriteAllText(Path.Combine(Inbox, "shared.log"), "a");
        var shared = Path.Combine(Inbox, "shared.log");
        using var writer = new FileStream(shared, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        for (var round = 0; round < 15; round++)
        {
            Pause(0.04);
            using var extra = new FileStream(shared, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            extra.WriteByte(1);
        }
    }

    [Fact]
    public void Dispose_WaitsForTheRunningBatchToFinish()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        organizer.Progress += progress =>
        {
            if (progress.Kind == WorkKind.CheckingNewFiles && !entered.IsSet)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(20));
            }
        };
        var service = StartService(organizer);
        Pause(0.3);
        MakeFile("late.txt");
        Assert.True(entered.Wait(PollTimeout), "the batch started");

        var disposer = new Thread(service.Dispose) { IsBackground = true };
        disposer.Start();
        var returnedEarly = disposer.Join(TimeSpan.FromMilliseconds(400));
        release.Set();

        Assert.False(returnedEarly, "Dispose must wait for the running batch");
        Assert.True(disposer.Join(PollTimeout));
        Assert.True(Exists(Path.Combine(Root, "Out", "late.txt")));
        Assert.Contains(Store.Query(), record => record.Status == ActivityStatus.Done && record.SourcePath.EndsWith("late.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void Process_SkipsABatchFromAWatcherThatIsNoLongerCurrent()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        var service = StartService(organizer);
        var file = MakeFile("stale.txt");
        using var stale = new FolderWatcher([new WatchRoot(Inbox, false)], TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(0.2), _ => { });

        service.ProcessForTests(stale, new Dictionary<string, IReadOnlyList<string>> { [Inbox] = [file] });

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Process_SkipsABatchWhenPaused()
    {
        var (organizer, _) = MakeOrganizer(MoveEverythingTo(Path.Combine(Root, "Out")));
        var service = StartService(organizer);
        var file = MakeFile("paused.txt");
        organizer.Settings = organizer.Settings with { Paused = true };

        service.ProcessForTests(service.CurrentWatcherForTests!, new Dictionary<string, IReadOnlyList<string>> { [Inbox] = [file] });

        Assert.True(File.Exists(file));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1e9, 1440)]
    [InlineData(double.NaN, 15)]
    [InlineData(double.PositiveInfinity, 15)]
    [InlineData(double.NegativeInfinity, 15)]
    [InlineData(30, 30)]
    public void RescanInterval_IsClamped(double minutes, double expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), WatchService.RescanInterval(minutes));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cleanup.ForEach(item => item.Dispose());
        }

        base.Dispose(disposing);
    }

    private sealed class Disposer(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
