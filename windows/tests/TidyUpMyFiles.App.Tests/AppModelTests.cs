using System.Diagnostics;
using System.IO;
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
