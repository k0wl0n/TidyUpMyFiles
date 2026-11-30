using Microsoft.Data.Sqlite;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>A temporary folder per test, removed on dispose. Ports SandboxTestCase from the macOS tests.</summary>
public abstract class SandboxTest : IDisposable
{
    // Task 7 adds Trash (SandboxTrash).

    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"TidyUpMyFilesTests-{Guid.NewGuid()}");

    public string Inbox { get; }

    public ActivityStore Store { get; }

    protected SandboxTest()
    {
        Inbox = Path.Combine(Root, "Inbox");
        Directory.CreateDirectory(Inbox);
        Store = new ActivityStore(Path.Combine(Root, "activity.sqlite"));
    }

    public string MakeFile(string name, string? folder = null, string contents = "hello")
    {
        var path = Path.Combine(folder ?? Inbox, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Store.Dispose();
            SqliteConnection.ClearAllPools();
        }

        if (disposing && Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
