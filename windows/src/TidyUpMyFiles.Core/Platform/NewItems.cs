using System.ComponentModel;
using System.Runtime.InteropServices;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>Creates items only where nothing is yet, so a step never takes over something another app just made.</summary>
internal static class NewItems
{
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    /// <exception cref="TargetTakenException">Something is already at <paramref name="path"/>.</exception>
    public static void CreateFolder(string path)
    {
        if (NativeMethods.CreateDirectoryW(PathTools.ExtendedLength(path), IntPtr.Zero))
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        if (error is ErrorAlreadyExists or ErrorFileExists)
        {
            throw new TargetTakenException(path);
        }

        throw new IOException($"Couldn't make the folder {path}", new Win32Exception(error));
    }

    /// <summary>True when an exception says the target name was already taken.</summary>
    public static bool IsAlreadyThere(Exception exception) =>
        exception is IOException && (exception.HResult & 0xFFFF) is ErrorAlreadyExists or ErrorFileExists;

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateDirectoryW(string path, IntPtr security);
    }
}
