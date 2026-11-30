using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Watch;

/// <summary>Runs the watcher for every enabled folder and re-checks folders periodically for age-based rules.</summary>
public sealed class WatchService(Organizer organizer, Action<ProcessResult> onChange) : IDisposable
{
    private readonly object gate = new();

    /// <summary>One batch at a time, whether it comes from the watcher or a scheduled rescan.</summary>
    private readonly object processGate = new();
    private FolderWatcher? watcher;
    private Timer? rescanTimer;

    /// <summary>Replaces the interval taken from the settings (for tests).</summary>
    internal TimeSpan? RescanIntervalOverride { get; set; }

    public bool IsRunning
    {
        get
        {
            lock (gate)
            {
                return watcher is not null;
            }
        }
    }

    /// <summary>Applies the current rules and settings: stops when paused, otherwise watches the enabled folders.</summary>
    public void Restart()
    {
        Stop();
        var settings = organizer.Settings;
        if (settings.Paused)
        {
            return;
        }

        var roots = organizer.Config.Folders.Where(folder => folder.Enabled)
            .Select(folder => new WatchRoot(folder.Path, folder.IncludeSubfolders)).ToList();
        if (roots.Count == 0)
        {
            return;
        }

        var newWatcher = new FolderWatcher(roots, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(settings.StableSeconds), Process);
        var interval = RescanIntervalOverride ?? TimeSpan.FromMinutes(Math.Max(1, settings.RescanMinutes));
        lock (gate)
        {
            watcher = newWatcher;
            rescanTimer = new Timer(_ => RescanAll(), null, interval, interval);
        }

        newWatcher.Start();
    }

    public void Stop()
    {
        FolderWatcher? oldWatcher;
        Timer? oldTimer;
        lock (gate)
        {
            oldWatcher = watcher;
            oldTimer = rescanTimer;
            watcher = null;
            rescanTimer = null;
        }

        oldTimer?.Dispose();
        oldWatcher?.Dispose();
    }

    public void Dispose() => Stop();

    public void Ignore(IEnumerable<string> paths)
    {
        FolderWatcher? current;
        lock (gate)
        {
            current = watcher;
        }

        current?.Ignore(paths);
    }

    /// <summary>Runs every enabled folder once (what "Run now" does for all folders).</summary>
    public IReadOnlyList<ProcessResult> RescanAll()
    {
        if (organizer.Settings.Paused)
        {
            return [];
        }

        lock (processGate)
        {
            return [.. organizer.Config.Folders.Where(folder => folder.Enabled).Select(folder =>
            {
                var result = organizer.RunNow(folder, "scheduled");
                Ignore(result.ProducedPaths);
                onChange(result);
                return result;
            })];
        }
    }

    private void Process(IReadOnlyDictionary<string, IReadOnlyList<string>> ready)
    {
        lock (processGate)
        {
            foreach (var (root, items) in ready)
            {
                if (organizer.FolderForRoot(root) is not { Enabled: true } folder)
                {
                    continue;
                }

                var result = organizer.Process(items, folder, "watch");
                Ignore(result.ProducedPaths);
                onChange(result);
            }
        }
    }
}
