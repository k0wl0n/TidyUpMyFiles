using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Trash;

namespace TidyUpMyFiles.Core.Storage;

public static class AppPaths
{
    private const string AppFolderName = "TidyUpMyFiles";

    /// <summary><c>TIDYUP_HOME</c> overrides the storage folder (used by tests and the CLI's <c>--home</c>).</summary>
    public static string SupportDirectory
    {
        get
        {
            if (Environment.GetEnvironmentVariable("TIDYUP_HOME") is { Length: > 0 } overridden)
            {
                return PathTools.ExpandTilde(overridden);
            }

            var roaming = PathTools.IsDemoHome
                ? Path.Combine(PathTools.HomeDirectory, "AppData", "Roaming")
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(roaming, AppFolderName);
        }
    }

    /// <summary>The Recycle Bin, or a <c>.Trash</c> folder inside the demo home.</summary>
    public static ITrashProvider DefaultTrash() =>
        PathTools.IsDemoHome ? new FolderTrash(Path.Combine(PathTools.HomeDirectory, ".Trash")) : new SystemTrash();

    /// <summary>What Smart Trash empties: the Recycle Bin, or the demo home's <c>.Trash</c> folder.</summary>
    public static ITrashListing DefaultTrashListing() =>
        PathTools.IsDemoHome ? new FolderTrashListing(Path.Combine(PathTools.HomeDirectory, ".Trash")) : new RecycleBinListing();

    public static string RulesFile => Path.Combine(SupportDirectory, "rules.yaml");

    public static string SettingsFile => Path.Combine(SupportDirectory, "settings.yaml");

    public static string DatabaseFile => Path.Combine(SupportDirectory, "activity.sqlite");

    /// <summary>Plain-text activity logs: <c>%LOCALAPPDATA%\TidyUpMyFiles\Logs</c>, or inside <c>TIDYUP_HOME</c> when that is set.</summary>
    public static string LogsDirectory
    {
        get
        {
            if (Environment.GetEnvironmentVariable("TIDYUP_HOME") is { Length: > 0 })
            {
                return Path.Combine(SupportDirectory, "Logs");
            }

            var local = PathTools.IsDemoHome
                ? Path.Combine(PathTools.HomeDirectory, "AppData", "Local")
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, AppFolderName, "Logs");
        }
    }
}
