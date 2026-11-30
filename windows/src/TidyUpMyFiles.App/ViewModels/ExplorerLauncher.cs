using System.Diagnostics;
using System.IO;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>Opens Windows Explorer on a file or folder. Paths are passed as separate arguments, never joined into a command line.</summary>
public static class ExplorerLauncher
{
    /// <summary>The Explorer window showing <paramref name="path"/> selected; its folder when the file is gone.</summary>
    public static ProcessStartInfo? SelectInfo(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            return Info("/select,", path);
        }

        return Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent) ? Info(parent) : null;
    }

    public static ProcessStartInfo OpenFolderInfo(string folder) => Info(folder);

    public static void Select(string path) => Start(SelectInfo(path));

    public static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Start(OpenFolderInfo(folder));
    }

    private static ProcessStartInfo Info(params string[] arguments)
    {
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    private static void Start(ProcessStartInfo? info)
    {
        if (info is null)
        {
            return;
        }

        try
        {
            using var process = Process.Start(info);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Explorer could not be started; nothing else to do.
        }
    }
}
