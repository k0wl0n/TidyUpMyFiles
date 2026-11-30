using Microsoft.Data.Sqlite;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Moves "recycled" items into the sandbox, so tests never touch the real Recycle Bin.</summary>
public sealed class SandboxTrash(string folder) : ITrashProvider
{
    private readonly FolderTrash inner = new(folder);

    public string Folder => inner.Folder;

    /// <summary>When set, behaves like a drive without a Recycle Bin: throws and leaves the item alone.</summary>
    public bool HasNoRecycleBin { get; set; }

    /// <summary>When set, recycling throws this (and leaves the item alone).</summary>
    public Exception? FailWith { get; set; }

    /// <summary>When set, recycled files are held open, so moving them back out fails (like a file another app opened).</summary>
    public bool LockTrashedItems { get; set; }

    private readonly List<FileStream> locks = [];

    public string Trash(string path)
    {
        if (HasNoRecycleBin)
        {
            throw new NoRecycleBinException(path);
        }

        if (FailWith is { } failure)
        {
            throw failure;
        }

        var trashed = inner.Trash(path);
        if (LockTrashedItems && File.Exists(trashed))
        {
            locks.Add(new FileStream(trashed, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        }

        return trashed;
    }

    public void ReleaseLocks()
    {
        locks.ForEach(handle => handle.Dispose());
        locks.Clear();
    }
}

public sealed class NoOpener : IFileOpener
{
    public void Open(string path)
    {
    }
}

/// <summary>A temporary folder per test, removed on dispose. Ports SandboxTestCase from the macOS tests.</summary>
public abstract class SandboxTest : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"TidyUpMyFilesTests-{Guid.NewGuid()}");

    public string Inbox { get; }

    public ActivityStore Store { get; }

    public SandboxTrash Trash { get; }

    /// <summary>
    /// The sandbox lives in the temp folder, which is inside the real AppData, so the guard protects a fake
    /// AppData inside the sandbox instead (all other off-limits places still apply).
    /// </summary>
    public SafetyGuard Guard { get; }

    protected SandboxTest()
    {
        Inbox = Path.Combine(Root, "Inbox");
        Directory.CreateDirectory(Inbox);
        Store = new ActivityStore(Path.Combine(Root, "activity.sqlite"));
        Trash = new SandboxTrash(Path.Combine(Root, "Trash"));
        Guard = new SafetyGuard(Root, [Path.Combine(Root, "AppData")]);
    }

    public string MakeFile(string name, string? folder = null, string contents = "hello")
    {
        var path = Path.Combine(folder ?? Inbox, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public ActionExecutor Executor(bool shell = false) => new(Store, Guard, Trash, new NoOpener(), allowShellScripts: shell);

    public UndoService Undoer() => new(Store, Trash, Guard);

    public ExecutionOutcome Run(Rule rule, string path)
    {
        var batch = Store.BeginBatch("test", Path.GetDirectoryName(path) ?? "");
        var facts = FileFactsReader.Read(path);
        var steps = new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local).Plan(rule, facts);
        return Executor().Execute(steps, facts, rule, batch);
    }

    public static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Trash.ReleaseLocks();
            Store.Dispose();
            SqliteConnection.ClearAllPools();
        }

        if (disposing && Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
