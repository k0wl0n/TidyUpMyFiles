using System.Diagnostics;
using System.IO;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Trash;

namespace TidyUpMyFiles.App.Tests;

public sealed class AppModelTests : IDisposable
{
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(8);

    private readonly object uiGate = new();
    private readonly List<AppModel> models = [];

    private string Root { get; } = Path.Combine(Path.GetTempPath(), $"TidyUpMyFilesAppTests-{Guid.NewGuid()}");

    private string Inbox => Path.Combine(Root, "Inbox");

    private string RulesFile => Path.Combine(Root, "rules.yaml");

    private string SettingsFile => Path.Combine(Root, "settings.yaml");

    public AppModelTests()
    {
        Directory.CreateDirectory(Inbox);
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox)]));
    }

    /// <summary>Runs posted work under one lock, standing in for the UI thread.</summary>
    private AppModel NewModel()
    {
        var model = new AppModel(new AppModelOptions
        {
            RulesFile = RulesFile,
            SettingsFile = SettingsFile,
            DatabaseFile = Path.Combine(Root, "activity.sqlite"),
            Trash = new FolderTrash(Path.Combine(Root, "Trash")),
            TrashListing = new FolderTrashListing(Path.Combine(Root, "Trash")),
            Opener = new NoOpener(),

            // The sandbox is in the temp folder, inside the real AppData; protect a fake AppData instead.
            Guardrail = new SafetyGuard(Root, [Path.Combine(Root, "AppData")]),
            PostToUi = action =>
            {
                lock (uiGate)
                {
                    action();
                }
            },
        });
        models.Add(model);
        return model;
    }

    private T OnUi<T>(Func<T> read)
    {
        lock (uiGate)
        {
            return read();
        }
    }

    private void OnUi(Action action)
    {
        lock (uiGate)
        {
            action();
        }
    }

    private bool WaitUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < PollTimeout)
        {
            if (OnUi(condition))
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return OnUi(condition);
    }

    private static Rule MoveEverythingTo(string destination) =>
        new("All", new Condition.All([]), [new RuleAction.Move(destination, true, ConflictPolicy.Rename)], Mode: RuleMode.Live);

    private string MakeFile(string name)
    {
        var path = Path.Combine(Inbox, name);
        File.WriteAllText(path, "hello");
        return path;
    }

    private const string BrokenYaml = "folders:\n  - path: [unclosed\n";

    private static Rule NamedRule(string name) => new(name, new Condition.All([]), [new RuleAction.Trash()]);

    [Fact]
    public void AppModel_ReloadsRulesWhenFileChanges()
    {
        var model = NewModel();

        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("From the command line")])]));

        Assert.True(WaitUntil(() => model.Config.Folders.Single().Rules.Count == 1), "the outside change is loaded");
        Assert.Equal("From the command line", OnUi(() => model.Config.Folders[0].Rules[0].Name));
        Assert.Contains("changed outside the app", OnUi(() => model.Message), StringComparison.Ordinal);
    }

    [Fact]
    public void AppModel_DoesNotTreatItsOwnSaveAsAnOutsideChange()
    {
        var model = NewModel();

        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));
        Thread.Sleep(1000);

        Assert.Null(OnUi(() => model.Message));
        Assert.Equal("Mine", new RulesStore(RulesFile).Load().Folders[0].Rules[0].Name);
    }

    [Fact]
    public void AppModel_PauseStopsWatcher()
    {
        var model = NewModel();
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning), "watching starts");

        OnUi(model.TogglePause);

        Assert.True(OnUi(() => model.Paused));
        Assert.True(WaitUntil(() => !model.WatcherIsRunning), "pause stops the watcher");
        Assert.True(new SettingsStore(SettingsFile).Load().Paused, "pause is saved");

        OnUi(model.TogglePause);

        Assert.True(WaitUntil(() => model.WatcherIsRunning), "resume starts it again");
        Assert.False(new SettingsStore(SettingsFile).Load().Paused);
    }

    [Fact]
    public void AppModel_DisposeStopsWatchingAndClosesTheLog()
    {
        var model = NewModel();
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning));

        model.Dispose();

        Assert.False(model.WatcherIsRunning);
        File.Delete(Path.Combine(Root, "activity.sqlite"));
    }

    [Fact]
    public void AppModel_SaysWhenAnOutsideEditCannotBeRead()
    {
        var model = NewModel();

        File.WriteAllText(RulesFile, BrokenYaml);

        Assert.True(WaitUntil(() => model.Message?.Contains("can't be read", StringComparison.Ordinal) == true), "the problem is shown");
        Assert.Equal(Inbox, OnUi(() => model.Config.Folders.Single().Path));
    }

    [Fact]
    public void AppModel_KeepsAnUnreadableRulesFileBeforeSavingOverIt()
    {
        var model = NewModel();
        const string Broken = BrokenYaml;
        File.WriteAllText(RulesFile, Broken);

        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));

        var kept = Directory.GetFiles(Root, "rules.unreadable-*.yaml");
        Assert.Single(kept);
        Assert.Equal(Broken, File.ReadAllText(kept[0]));
        Assert.Equal("Mine", new RulesStore(RulesFile).Load().Folders[0].Rules[0].Name);
        Assert.Contains(Path.GetFileName(kept[0]), OnUi(() => model.Message), StringComparison.Ordinal);
    }

    [Fact]
    public void AppModel_WatcherStillTidiesAfterACancelledRun()
    {
        var output = Path.Combine(Root, "Out");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [MoveEverythingTo(output)])]));
        new SettingsStore(SettingsFile).Save(new AppSettings { StableSeconds = 0.2 });
        var model = NewModel();
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning));

        OnUi(() =>
        {
            model.RunNowAll();
            model.CancelWork();
        });
        Assert.True(WaitUntil(() => !model.Busy), "the cancelled run ends");
        Thread.Sleep(300);
        MakeFile("arrived later.txt");

        Assert.True(WaitUntil(() => File.Exists(Path.Combine(output, "arrived later.txt"))), "the watcher still moves new files");
    }

    [Fact]
    public void AppModel_AISuggestionsWaitWhileBusy()
    {
        var model = NewModel();
        OnUi(() => model.Settings = model.Settings with { Ai = model.Settings.Ai with { Enabled = true } });

        OnUi(() =>
        {
            model.RunNowAll();
            model.RequestAISuggestions(model.Config.Folders[0]);
            Assert.StartsWith("Already busy", model.Message, StringComparison.Ordinal);
        });

        Assert.True(WaitUntil(() => !model.Busy));
    }

    [Fact]
    public void AppModel_RetriesAFailedSaveWhenClosing()
    {
        var model = NewModel();
        using (new FileStream(RulesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));
            Assert.StartsWith("Could not save rules", OnUi(() => model.Message), StringComparison.Ordinal);
        }

        model.Dispose();

        Assert.Equal("Mine", new RulesStore(RulesFile).Load().Folders[0].Rules[0].Name);
    }

    [Fact]
    public void AppModel_KeepsUnsavedEditsInAFileWhenTheLastSaveFails()
    {
        var model = NewModel();
        using (new FileStream(RulesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));
            model.Dispose();
        }

        var unsaved = Assert.Single(Directory.GetFiles(Root, "rules.unsaved-*.yaml"));
        Assert.Equal("Mine", new RulesStore(unsaved).Load().Folders[0].Rules[0].Name);
        Assert.Empty(new RulesStore(RulesFile).Load().Folders[0].Rules);
    }

    [Fact]
    public void AppModel_DisposeIsSafeToCallTwiceAndFromTwoThreads()
    {
        var model = NewModel();
        OnUi(model.StartWatching);

        var other = new Thread(model.Dispose);
        other.Start();
        model.Dispose();
        other.Join();
        model.Dispose();

        Assert.False(model.WatcherIsRunning);
    }

    public void Dispose()
    {
        models.ForEach(model => model.Dispose());
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class NoOpener : IFileOpener
    {
        public void Open(string path)
        {
        }
    }
}
