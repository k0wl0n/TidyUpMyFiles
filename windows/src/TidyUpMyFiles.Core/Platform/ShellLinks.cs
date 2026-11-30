using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>Explorer shortcuts (<c>.lnk</c> files), the Windows stand-in for Finder aliases.</summary>
public static class ShellLinks
{
    private const int MaxPath = 32_768;
    private const int StgmRead = 0;
    private const uint SlgpRawPath = 0x4;

    private static readonly Guid ShellLinkClassId = new("00021401-0000-0000-C000-000000000046");

    /// <summary>Makes a shortcut at <paramref name="linkPath"/> that opens <paramref name="targetPath"/>. Never replaces anything.</summary>
    public static void Create(string linkPath, string targetPath) => Create(linkPath, targetPath, created: () => { });

    /// <param name="created">Called once the file at <paramref name="linkPath"/> has been made here.</param>
    /// <exception cref="TargetTakenException">Something is already at <paramref name="linkPath"/>.</exception>
    internal static void Create(string linkPath, string targetPath, Action created)
    {
        // The name is claimed with a create-new call first, because saving the shortcut would replace an existing file.
        // A folder at the name makes Windows answer "access denied" rather than "already exists".
        try
        {
            new FileStream(linkPath, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            && (NewItems.IsAlreadyThere(exception) || Directory.Exists(linkPath)))
        {
            throw new TargetTakenException(linkPath);
        }

        created();
        StaThread.Run("TidyUpMyFiles shortcut", () => WithShellLink(link =>
        {
            link.SetPath(targetPath);
            link.SetWorkingDirectory(Path.GetDirectoryName(targetPath) ?? "");
            ((IPersistFile)link).Save(linkPath, fRemember: true);
        }));
    }

    /// <summary>Where the shortcut points, or null when it holds no file path.</summary>
    public static string? Target(string linkPath) => StaThread.Run("TidyUpMyFiles shortcut", () =>
    {
        string? target = null;
        WithShellLink(link =>
        {
            ((IPersistFile)link).Load(linkPath, StgmRead);
            var buffer = Marshal.AllocCoTaskMem(MaxPath * sizeof(char));
            try
            {
                link.GetPath(buffer, MaxPath, IntPtr.Zero, SlgpRawPath);
                target = Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                Marshal.FreeCoTaskMem(buffer);
            }
        });
        return string.IsNullOrEmpty(target) ? null : target;
    });

    private static void WithShellLink(Action<IShellLinkW> work)
    {
        var type = Type.GetTypeFromCLSID(ShellLinkClassId, throwOnError: true)!;
        var link = (IShellLinkW)Activator.CreateInstance(type)!;
        try
        {
            work(link);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    /// <summary>Only the members used here are typed; the rest keep their vtable slots.</summary>
    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int maxLength, IntPtr findData, uint flags);

        void GetIDList(out IntPtr itemList);

        void SetIDList(IntPtr itemList);

        void GetDescription(IntPtr name, int maxLength);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory(IntPtr directory, int maxLength);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

        void GetArguments(IntPtr arguments, int maxLength);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out short hotkey);

        void SetHotkey(short hotkey);

        void GetShowCmd(out int showCommand);

        void SetShowCmd(int showCommand);

        void GetIconLocation(IntPtr iconPath, int maxLength, out int iconIndex);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
