using System.Diagnostics;
using System.IO;

namespace TidyUpMyFiles.App.Platform;

/// <summary>
/// What the MSI runs before it replaces or removes the files: <c>--quit</c> closes the running copy (updates),
/// <c>--uninstall</c> also removes this copy's start-at-sign-in entry.
/// </summary>
internal static class InstallerCommands
{
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(60);

    public static bool TryRun(string[] args)
    {
        switch (args)
        {
            case ["--quit"]:
                QuitCopiesInThisFolder();
                return true;
            case ["--uninstall"]:
                QuitCopiesInThisFolder();
                if (Environment.ProcessPath is { } executable)
                {
                    new LaunchAtLogin().DisableIfPointsTo(executable);
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>Waits until no other copy runs from this folder, so the installer finds no files in use.</summary>
    private static void QuitCopiesInThisFolder()
    {
        var folder = Path.GetDirectoryName(Environment.ProcessPath);
        var running = Process.GetProcessesByName("TidyUpMyFiles");
        var copies = running.Where(process => process.Id != Environment.ProcessId && RunsFrom(process, folder)).ToList();
        foreach (var other in running.Except(copies))
        {
            other.Dispose();
        }

        if (copies.Count == 0)
        {
            // A copy running from somewhere else (an unzipped one) keeps running.
            return;
        }

        SingleInstance.AskRunningCopyToQuit();
        var deadline = DateTime.UtcNow + QuitTimeout;
        foreach (var process in copies)
        {
            using (process)
            {
                var left = deadline - DateTime.UtcNow;
                process.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
        }
    }

    private static bool RunsFrom(Process process, string? folder)
    {
        try
        {
            return folder is not null
                && string.Equals(Path.GetDirectoryName(process.MainModule?.FileName), folder, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Exited meanwhile, or belongs to someone else.
            return false;
        }
    }
}
