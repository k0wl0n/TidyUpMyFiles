using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Watch;

/// <summary>
/// Runs the watcher for every enabled folder and re-checks folders periodically for age-based rules.
/// <paramref name="onChange"/> is called with no lock held, but on a background thread: it must not block for long.
/// </summary>
public sealed class WatchService(Organizer organizer, Action<ProcessResult> onChange) : IDisposable
{
    private readonly object gate = new();

    /// <summary>One batch at a time, whether it comes from the watcher or a scheduled rescan.</summary>
    private readonly object processGate = new();
    private FolderWatcher? watcher;
    private Timer? rescanTimer;

    /// <summary>Replaces the interval taken from the settings (for tests).</summary>
    internal TimeSpan? RescanIntervalOverride { get; set; }

    private const double DefaultRescanMinutes = 15;

    /// <summary>The settings value as a safe timer period: 1 minute to 1 day, and the default for NaN or infinity.</summary>
    internal static TimeSpan RescanInterval(double minutes) =>
        TimeSpan.FromMinutes(double.IsFinite(minutes) ? Math.Clamp(minutes, 1, 1440) : DefaultRescanMinutes);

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
            .Select(folder => new WatchRoot(folder.FullPath, folder.IncludeSubfolders)).ToList();
        if (roots.Count == 0)
        {
            return;
        }

        FolderWatcher? newWatcher = null;
        newWatcher = new FolderWatcher(roots, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(settings.StableSeconds),
            ready => Process(newWatcher!, ready));
        var interval = RescanIntervalOverride ?? RescanInterval(settings.RescanMinutes);
        lock (gate)
        {
            watcher = newWatcher;
            rescanTimer = new Timer(_ => RescanOnTimer(), null, interval, interval);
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

    /// <summary>Stops watching, then waits for a batch already running so its undo records are written before the log closes.</summary>
    public void Dispose()
    {
        Stop();
        lock (processGate)
        {
        }
    }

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

        List<ProcessResult> results = [];
        lock (processGate)
        {
            foreach (var folder in organizer.Config.Folders.Where(folder => folder.Enabled))
            {
                var result = organizer.RunNow(folder, "scheduled");
                Ignore(result.ProducedPaths);
                results.Add(result);
            }
        }

        results.ForEach(Report);
        return results;
    }

    private void RescanOnTimer()
    {
        try
        {
            RescanAll();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A failing scan or handler must not end the app; the next tick tries again.
        }
    }

    internal FolderWatcher? CurrentWatcherForTests => CurrentWatcher;

    private FolderWatcher? CurrentWatcher
    {
        get
        {
            lock (gate)
            {
                return watcher;
            }
        }
    }

    internal void ProcessForTests(FolderWatcher source, IReadOnlyDictionary<string, IReadOnlyList<string>> ready) => Process(source, ready);

    private void Process(FolderWatcher source, IReadOnlyDictionary<string, IReadOnlyList<string>> ready)
    {
        List<ProcessResult> results = [];
        lock (processGate)
        {
            // A batch that waited while the service stopped, restarted or paused belongs to a watcher that is gone.
            if (!ReferenceEquals(CurrentWatcher, source) || organizer.Settings.Paused)
            {
                return;
            }

            foreach (var (root, items) in ready)
            {
                if (organizer.FolderForRoot(root) is not { Enabled: true } folder)
                {
                    continue;
                }

                var result = organizer.Process(items, folder, "watch");
                Ignore(result.ProducedPaths);
                results.Add(result);
            }
        }

        results.ForEach(Report);
    }

    /// <summary>Never called while a lock is held, so a handler may stop or restart the service.</summary>
    private void Report(ProcessResult result) => onChange(result);
}
