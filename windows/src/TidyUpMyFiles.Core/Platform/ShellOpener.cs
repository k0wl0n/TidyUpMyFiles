using System.ComponentModel;
using System.Runtime.InteropServices;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>Opens an item with its default app, like double-clicking it in Explorer.</summary>
public sealed class SystemOpener : IFileOpener
{
    private const uint SeeMaskNoAsync = 0x0000_0100;
    private const uint SeeMaskFlagNoUi = 0x0000_0400;
    private const int ShowNormal = 1;

    public void Open(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FileNotFoundException($"{path} is no longer there", path);
        }

        StaThread.Run("TidyUpMyFiles open", () =>
        {
            var info = new ShellExecuteInfo
            {
                Size = Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = SeeMaskNoAsync | SeeMaskFlagNoUi,
                Verb = "open",
                File = path,
                Directory = Path.GetDirectoryName(path),
                Show = ShowNormal,
            };
            if (!NativeMethods.ShellExecuteExW(ref info))
            {
                throw new IOException($"Windows couldn't open {Path.GetFileName(path)}",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string? Verb;
        public string File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public IntPtr InstanceApp;
        public IntPtr ItemList;
        public string? Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr IconOrMonitor;
        public IntPtr Process;
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
    }
}
