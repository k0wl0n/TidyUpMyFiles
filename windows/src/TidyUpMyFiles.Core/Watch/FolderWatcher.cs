using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Watch;

public sealed record WatchRoot(string Path, bool IncludeSubfolders);

/// <summary>
/// Watches folders and reports items once they have stopped changing.
/// An item is ready when no event arrived for it, its size and last-write time stayed the same for the stable time,
/// and no other program still holds it open.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private const int BufferSize = 64 * 1024;

    private static readonly TimeSpan DefaultIgnoreWindow = TimeSpan.FromSeconds(10);

    // Not LastAccess or Attributes: the app restores access times and writes tags, which must not cause loops.
    private const NotifyFilters Filters = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size
        | NotifyFilters.LastWrite | NotifyFilters.CreationTime;

    private const int MaxBackoffMilliseconds = 30_000;

    private sealed record Pending(string Root, long Size, DateTime LastWriteUtc, long LastChangeTick, long NextCheckTick = 0, int BackoffMilliseconds = 0);

    private readonly object gate = new();
    private readonly List<WatchRoot> roots;
    private readonly TimeSpan pollInterval;
    private readonly TimeSpan stable;
    private readonly Action<IReadOnlyDictionary<string, IReadOnlyList<string>>> onReady;
    private readonly Dictionary<string, Pending> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> ignoredUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> watchers = [];
    private Timer? timer;
    private bool running;

    public FolderWatcher(IReadOnlyList<WatchRoot> roots, TimeSpan latency, TimeSpan stable,
        Action<IReadOnlyDictionary<string, IReadOnlyList<string>>> onReady)
    {
        this.roots = [.. roots.Select(root => new WatchRoot(PathTools.Canonical(root.Path), root.IncludeSubfolders))];
        pollInterval = latency < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : latency;
        this.stable = stable;
        this.onReady = onReady;
    }

    public void Start()
    {
        lock (gate)
        {
            if (running || roots.Count == 0)
            {
                return;
            }

            running = true;
            foreach (var root in roots.Where(root => Directory.Exists(root.Path)))
            {
                watchers.Add(CreateWatcher(root));
            }

            timer = new Timer(_ => Guarded(Tick), null, pollInterval, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stops watching; no new report starts afterwards (one already running may finish). Safe to call more than once.</summary>
    public void Stop()
    {
        List<FileSystemWatcher> oldWatchers;
        Timer? oldTimer;
        lock (gate)
        {
            running = false;
            oldWatchers = [.. watchers];
            watchers.Clear();
            oldTimer = timer;
            timer = null;
            pending.Clear();
        }

        foreach (var watcher in oldWatchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        oldTimer?.Dispose();
    }

    public void Dispose() => Stop();

    /// <summary>Paths the app itself just created; their events are ignored for a few seconds to avoid loops.</summary>
    public void Ignore(IEnumerable<string> paths, TimeSpan? forHowLong = null)
    {
        var until = DateTime.UtcNow + (forHowLong ?? DefaultIgnoreWindow);
        lock (gate)
        {
            foreach (var path in paths)
            {
                ignoredUntil[PathTools.Canonical(path)] = until;
            }
        }
    }

    internal int? BackoffMillisecondsForTests(string path)
    {
        lock (gate)
        {
            return pending.TryGetValue(PathTools.Canonical(path), out var item) ? item.BackoffMilliseconds : null;
        }
    }

    /// <summary>
    /// Watcher events, timers and thread-pool work must never throw: an unhandled exception there ends the whole app.
    /// A path that cannot be read (for example a link loop) is simply left out.
    /// </summary>
    private static void Guarded(Action work)
    {
        try
        {
            work();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Ignored on purpose; the next event or rescan tries again.
        }
    }

    /// <summary>Stands in for the buffer overflow Windows reports when too many events arrive at once.</summary>
    internal void RaiseErrorForTests(string root) => OnError(PathTools.Canonical(root), new InternalBufferOverflowException());

    private FileSystemWatcher CreateWatcher(WatchRoot root)
    {
        var watcher = new FileSystemWatcher(root.Path)
        {
            IncludeSubdirectories = root.IncludeSubfolders,
            InternalBufferSize = BufferSize,
            NotifyFilter = Filters,
        };
        watcher.Created += (_, args) => Guarded(() => Received(args.FullPath));
        watcher.Changed += (_, args) => Guarded(() => Received(args.FullPath));
        watcher.Deleted += (_, args) => Guarded(() => Received(args.FullPath));
        watcher.Renamed += (_, args) => Guarded(() =>
        {
            Received(args.OldFullPath);
            Received(args.FullPath);
        });
        watcher.Error += (_, args) => Guarded(() => OnError(root.Path, args.GetException()));
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>Events were lost, so everything in the root is looked at again.</summary>
    private void OnError(string rootPath, Exception error)
    {
        _ = error;
        ThreadPool.QueueUserWorkItem(_ => Guarded(() => Rescan(rootPath)));
    }

    private void Rescan(string rootPath)
    {
        var root = roots.FirstOrDefault(candidate => PathTools.SamePath(candidate.Path, rootPath));
        if (root is null)
        {
            return;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = root.IncludeSubfolders, IgnoreInaccessible = true };
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(root.Path, "*", options))
            {
                Guarded(() => Received(path));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The folder went away; the next event or rescan sorts it out.
        }
    }

    private void Received(string rawPath)
    {
        if (PartialFiles.ShouldIgnore(rawPath))
        {
            return;
        }

        var path = PathTools.Canonical(rawPath);
        var now = DateTime.UtcNow;
        var tick = Environment.TickCount64;
        lock (gate)
        {
            if (!running || RootFor(path) is not { } root)
            {
                return;
            }

            foreach (var expired in ignoredUntil.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToList())
            {
                ignoredUntil.Remove(expired);
            }

            if (ignoredUntil.ContainsKey(path))
            {
                return;
            }

            if (Snapshot(path) is { } snapshot)
            {
                pending[path] = new Pending(root, snapshot.Size, snapshot.LastWriteUtc, tick);
            }
            else
            {
                pending.Remove(path);
            }
        }
    }

    /// <summary>The watched root an event belongs to, or null when it is deeper than the root allows.</summary>
    private string? RootFor(string path)
    {
        foreach (var root in roots)
        {
            var prefix = root.Path.EndsWith('\\') ? root.Path : root.Path + "\\";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = path[prefix.Length..];
            if (root.IncludeSubfolders)
            {
                // Nested items count too, unless a folder on the way is hidden.
                return relative.Split('\\').Any(part => part.StartsWith('.')) ? null : root.Path;
            }

            return relative.Contains('\\') ? null : root.Path;
        }

        return null;
    }

    private void Tick()
    {
        try
        {
            CheckPending();
        }
        finally
        {
            Rearm();
        }
    }

    private void Rearm()
    {
        lock (gate)
        {
            if (running)
            {
                timer?.Change(pollInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private bool IsRunning()
    {
        lock (gate)
        {
            return running;
        }
    }

    private void CheckPending()
    {
        Dictionary<string, List<string>> ready = new(StringComparer.OrdinalIgnoreCase);
        var tick = Environment.TickCount64;
        var now = DateTime.UtcNow;
        lock (gate)
        {
            foreach (var (path, item) in pending.ToList())
            {
                if (tick < item.NextCheckTick)
                {
                    continue;
                }

                if (Snapshot(path) is not { } snapshot)
                {
                    pending.Remove(path);
                    continue;
                }

                if (snapshot.Size != item.Size || snapshot.LastWriteUtc != item.LastWriteUtc)
                {
                    pending[path] = item with { Size = snapshot.Size, LastWriteUtc = snapshot.LastWriteUtc, LastChangeTick = tick, NextCheckTick = 0, BackoffMilliseconds = 0 };
                    continue;
                }

                if (tick - item.LastChangeTick < stable.TotalMilliseconds)
                {
                    continue;
                }

                if (IsLockedByAnotherProgram(path))
                {
                    // Wait longer each time, so a file another program keeps open is not probed forever.
                    var backoff = item.BackoffMilliseconds == 0
                        ? (int)pollInterval.TotalMilliseconds * 2
                        : Math.Min(item.BackoffMilliseconds * 2, MaxBackoffMilliseconds);
                    pending[path] = item with { BackoffMilliseconds = backoff, NextCheckTick = tick + backoff };
                    continue;
                }

                pending.Remove(path);
                if (PartialFiles.HasPartialSibling(path) || (ignoredUntil.TryGetValue(path, out var until) && until > now))
                {
                    continue;
                }

                if (!ready.TryGetValue(item.Root, out var items))
                {
                    ready[item.Root] = items = [];
                }

                items.Add(path);
            }
        }

        if (ready.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> batch = ready.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<string>)[.. entry.Value.Order(StringComparer.Ordinal)],
            StringComparer.OrdinalIgnoreCase);
        if (IsRunning())
        {
            Guarded(() => onReady(batch));
        }
    }

    private static (long Size, DateTime LastWriteUtc)? Snapshot(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var file = new FileInfo(path);
                return (file.Length, file.LastWriteTimeUtc);
            }

            return Directory.Exists(path) ? (0, new DirectoryInfo(path).LastWriteTimeUtc) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Only a program that holds the file exclusively fails this. The probe allows every kind of sharing, so it never blocks another program.</summary>
    private static bool IsLockedByAnotherProgram(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
