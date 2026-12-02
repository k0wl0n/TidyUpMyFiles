using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TidyUpMyFiles.App;

/// <summary>While a step runs, Windows shows why TidyUpMyFiles asks sign-out or shutdown to wait.</summary>
internal sealed class ShutdownBlocker(Window window)
{
    private const string Reason = "TidyUpMyFiles is finishing a step so it can be undone";

    public bool IsBlocking { get; private set; }

    public void Set(bool block)
    {
        if (block == IsBlocking)
        {
            return;
        }

        // Never EnsureHandle: it throws once the window has closed. Without a handle there is nothing to block or release.
        var handle = new WindowInteropHelper(window).Handle;
        if (block)
        {
            IsBlocking = handle != IntPtr.Zero && NativeMethods.ShutdownBlockReasonCreate(handle, Reason);
            return;
        }

        if (handle != IntPtr.Zero)
        {
            NativeMethods.ShutdownBlockReasonDestroy(handle);
        }

        IsBlocking = false;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShutdownBlockReasonDestroy(IntPtr window);
    }
}
