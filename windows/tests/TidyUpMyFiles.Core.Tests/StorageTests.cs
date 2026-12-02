using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

[Collection("Environment")]
public sealed class AppPathsTests : SandboxTest
{
    private static void WithEnvironment(string? demoHome, string? tidyupHome, Action body)
    {
        var previousDemo = Environment.GetEnvironmentVariable("TIDYUP_DEMO_HOME");
        var previousHome = Environment.GetEnvironmentVariable("TIDYUP_HOME");
        Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", demoHome);
        Environment.SetEnvironmentVariable("TIDYUP_HOME", tidyupHome);
        try
        {
            body();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", previousDemo);
            Environment.SetEnvironmentVariable("TIDYUP_HOME", previousHome);
        }
    }

    [Fact]
    public void AppPaths_UseAppDataAndDemoHome()
    {
        WithEnvironment(null, null, () =>
        {
            var support = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TidyUpMyFiles");
            Assert.Equal(support, AppPaths.SupportDirectory);
            Assert.Equal(Path.Combine(support, "rules.yaml"), AppPaths.RulesFile);
            Assert.Equal(Path.Combine(support, "settings.yaml"), AppPaths.SettingsFile);
            Assert.Equal(Path.Combine(support, "activity.sqlite"), AppPaths.DatabaseFile);
            Assert.Equal(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TidyUpMyFiles", "Logs"),
                AppPaths.LogsDirectory);
            Assert.IsType<SystemTrash>(AppPaths.DefaultTrash());
        });

        WithEnvironment(Root, null, () =>
        {
            var support = Path.Combine(Root, "AppData", "Roaming", "TidyUpMyFiles");
            Assert.Equal(support, AppPaths.SupportDirectory);
            Assert.Equal(Path.Combine(support, "rules.yaml"), AppPaths.RulesFile);
            Assert.Equal(Path.Combine(Root, "AppData", "Local", "TidyUpMyFiles", "Logs"), AppPaths.LogsDirectory);
            var trash = Assert.IsType<FolderTrash>(AppPaths.DefaultTrash());
            Assert.Equal(Path.Combine(Root, ".Trash"), trash.Folder);
        });
    }

    [Fact]
    public void AppPaths_TidyupHomeReplacesTheSupportFolder()
    {
        var custom = Path.Combine(Root, "custom");

        WithEnvironment(null, custom, () =>
        {
            Assert.Equal(custom, AppPaths.SupportDirectory);
            Assert.Equal(Path.Combine(custom, "activity.sqlite"), AppPaths.DatabaseFile);
            Assert.Equal(Path.Combine(custom, "Logs"), AppPaths.LogsDirectory);
            Assert.IsType<SystemTrash>(AppPaths.DefaultTrash());
        });

        WithEnvironment(Root, custom, () => Assert.Equal(custom, AppPaths.SupportDirectory));
    }
}

public sealed class StorageTests : SandboxTest
{
    private string RulesPath => Path.Combine(Root, "store", "rules.yaml");

    private static RulesConfig ConfigWith(int ruleCount) => new(Folders:
    [
        new WatchedFolder("~/Downloads", Rules:
        [
            .. Enumerable.Range(0, ruleCount).Select(index =>
                new Rule($"Rule {index}", new Condition.Kind(FileKind.Pdf),
                         [new RuleAction.Move($"~/Documents/PDF {index}", true, ConflictPolicy.Rename)])),
        ]),
    ]);

    [Fact]
    public void RulesStore_MissingFileMeansNoRulesYet()
    {
        Assert.Equal(new RulesConfig(), new RulesStore(RulesPath).Load());
    }

    [Fact]
    public void RulesStore_SavesAndLoadsAndCreatesTheFolder()
    {
        var store = new RulesStore(RulesPath);
        var config = ConfigWith(3);

        store.Save(config);
        store.Save(config);

        Assert.Equal(config, store.Load());
        Assert.StartsWith("# TidyUpMyFiles rules", File.ReadAllText(RulesPath), StringComparison.Ordinal);
        Assert.Equal([RulesPath], Directory.GetFiles(Path.GetDirectoryName(RulesPath)!));
    }

    [Fact]
    public async Task RulesStore_SaveIsAtomic()
    {
        var store = new RulesStore(RulesPath);
        store.Save(ConfigWith(1));
        var versions = Enumerable.Range(1, 40).Select(ConfigWith).ToList();
        const int MinimumWrites = 100;
        const int MinimumReads = 100;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        var reads = 0;
        var writes = 0;
        using var firstReadDone = new ManualResetEventSlim();

        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested && (Volatile.Read(ref writes) < MinimumWrites || Volatile.Read(ref reads) < MinimumReads))
            {
                try
                {
                    var loaded = store.Load();
                    Interlocked.Increment(ref reads);
                    if (!versions.Contains(loaded))
                    {
                        failures.Add($"unexpected content with {loaded.Folders.Count} folders");
                    }
                }
                catch (Exception error)
                {
                    failures.Add(error.Message);
                }

                firstReadDone.Set();
            }
        });

        Assert.True(firstReadDone.Wait(TimeSpan.FromSeconds(15)), "the reader never completed a read");
        while (!stop.IsCancellationRequested && (writes < MinimumWrites || Volatile.Read(ref reads) < MinimumReads))
        {
            store.Save(versions[writes % versions.Count]);
            Interlocked.Increment(ref writes);
        }

        await reader;
        Assert.Empty(failures.Distinct());
        Assert.True(writes >= MinimumWrites && reads >= MinimumReads, $"writes {writes}, reads {reads}");
    }

    [Fact]
    public void SettingsStore_RoundTripsAndFallsBackToDefaults()
    {
        var path = Path.Combine(Root, "store", "settings.yaml");
        var store = new SettingsStore(path);
        Assert.Equal(new AppSettings(), store.Load());

        var settings = new AppSettings { Paused = true, RescanMinutes = 5, AllowShellScripts = true };
        store.Save(settings);
        Assert.Equal(settings, store.Load());

        File.WriteAllText(path, "paused: [not, a, bool");
        Assert.Equal(new AppSettings(), store.Load());
    }
}
