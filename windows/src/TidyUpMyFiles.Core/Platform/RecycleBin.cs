using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>The item's drive can't recycle (network shares, USB sticks): the item was left where it is.</summary>
public sealed class NoRecycleBinException(string path)
    : IOException($"{DisplayName(path)} was left where it is: this drive has no Recycle Bin")
{
    public string ItemPath { get; } = path;

    private static string DisplayName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length > 0 ? name : path;
    }
}

/// <summary>Recycling failed; the message is already in plain words and the item stayed where it was.</summary>
public sealed class RecycleFailedException(string message, int hresult) : IOException(message, hresult);

/// <summary>
/// Sends items to the Recycle Bin with the shell's <c>IFileOperation</c> (what Explorer uses) and returns the
/// <c>$R…</c> path the item got there, so undo can move it back. It never deletes: drives without a Recycle Bin
/// are refused up front, and the shell is stopped before any delete that would not be recycled.
/// </summary>
internal static class RecycleBin
{
    private const uint FofSilent = 0x0004;
    private const uint FofNoConfirmation = 0x0010;
    private const uint FofNoConfirmMkdir = 0x0200;
    private const uint FofNoErrorUi = 0x0400;
    private const uint FofNoUi = FofSilent | FofNoConfirmation | FofNoConfirmMkdir | FofNoErrorUi;
    private const uint FofxRecycleOnDelete = 0x0008_0000;
    private const uint FofxEarlyFailure = 0x0010_0000;

    /// <summary>TSF_DELETE_RECYCLE_IF_POSSIBLE: set in <c>PreDeleteItem</c> only when the item will be recycled.</summary>
    private const uint TsfDeleteRecycleIfPossible = 0x80;

    private const uint SigdnFileSysPath = 0x8005_8000;
    private const int ErrorCancelled = unchecked((int)0x8007_04C7);

    private const int Win32FileNotFound = unchecked((int)0x8007_0002);
    private const int Win32PathNotFound = unchecked((int)0x8007_0003);
    private const int Win32AccessDenied = unchecked((int)0x8007_0005);
    private const int Win32SharingViolation = unchecked((int)0x8007_0020);
    private const int Win32LockViolation = unchecked((int)0x8007_0021);
    private const int Win32FileNameTooLong = unchecked((int)0x8007_00CE);
    private const int CopyEngineAccessDeniedSource = unchecked((int)0x8027_0021);
    private const int CopyEngineAccessDeniedDestination = unchecked((int)0x8027_0022);
    private const int CopyEnginePathTooDeepSource = unchecked((int)0x8027_001D);
    private const int CopyEnginePathTooDeepDestination = unchecked((int)0x8027_001E);
    private const int CopyEnginePathNotFoundSource = unchecked((int)0x8027_0023);
    private const int CopyEnginePathNotFoundDestination = unchecked((int)0x8027_0024);
    private const int CopyEngineSharingViolationSource = unchecked((int)0x8027_0027);
    private const int CopyEngineSharingViolationDestination = unchecked((int)0x8027_0028);
    private const int CopyEngineRecycleForceNuke = unchecked((int)0x8027_0036);
    private const int CopyEngineRecycleSizeTooBig = unchecked((int)0x8027_0037);
    private const int CopyEngineRecyclePathTooLong = unchecked((int)0x8027_0038);
    private const int CopyEngineRecycleBinNotFound = unchecked((int)0x8027_003A);

    private static readonly Guid FileOperationClassId = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    public static string Recycle(string path)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(PathTools.StripDevicePrefix(path)));
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            throw new FileNotFoundException($"{fullPath} is no longer there", fullPath);
        }

        if (!HasRecycleBin(fullPath))
        {
            throw new NoRecycleBinException(fullPath);
        }

        // The shell's file operations are apartment-threaded COM objects; a thread of our own keeps
        // callers on thread-pool threads working.
        string? recycled = null;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                recycled = RecycleOnThisThread(fullPath);
            }
#pragma warning disable CA1031 // Anything left unhandled on this thread would end the app; it goes back to the caller.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        })
        {
            IsBackground = true,
            Name = "TidyUpMyFiles Recycle Bin",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return recycled!;
    }

    /// <summary>UNC paths, network drives and removable drives (USB sticks) delete for good on Windows, so they don't count.</summary>
    private static bool HasRecycleBin(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Ram))
            {
                return false;
            }
        }
        catch (ArgumentException)
        {
            return false;
        }

        var info = new RecycleBinInfo { Size = (uint)Marshal.SizeOf<RecycleBinInfo>() };
        return NativeMethods.SHQueryRecycleBinW(root, ref info) == 0;
    }

    private static string RecycleOnThisThread(string fullPath)
    {
        var operationType = Type.GetTypeFromCLSID(FileOperationClassId, throwOnError: true)!;
        var operation = (IFileOperation)Activator.CreateInstance(operationType)!;
        IShellItem? item = null;
        var sink = new DeleteSink();
        uint cookie = 0;
        var advised = false;
        try
        {
            operation.SetOperationFlags(FofNoUi | FofxRecycleOnDelete | FofxEarlyFailure);
            var itemInterface = typeof(IShellItem).GUID;
            var created = NativeMethods.SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref itemInterface, out item);
            if (created < 0)
            {
                throw Failure(fullPath, created);
            }

            operation.Advise(sink, out cookie);
            advised = true;
            operation.DeleteItem(item, null);
            try
            {
                operation.PerformOperations();
            }
            catch (COMException error) when (!sink.RefusedPermanentDelete)
            {
                throw Failure(fullPath, error.HResult);
            }
            catch (COMException)
            {
                throw new NoRecycleBinException(fullPath);
            }

            return Outcome(fullPath, sink);
        }
        finally
        {
            if (advised)
            {
                operation.Unadvise(cookie);
            }

            if (item is not null)
            {
                Marshal.ReleaseComObject(item);
            }

            Marshal.ReleaseComObject(operation);
        }
    }

    private static string Outcome(string fullPath, DeleteSink sink)
    {
        var stillThere = File.Exists(fullPath) || Directory.Exists(fullPath);
        if (sink.RefusedPermanentDelete)
        {
            throw new NoRecycleBinException(fullPath);
        }

        if (sink.DeleteResult < 0)
        {
            throw Failure(fullPath, sink.DeleteResult);
        }

        if (sink.RecycledPath is { } recycled && !stillThere)
        {
            return recycled;
        }

        if (stillThere)
        {
            throw new NoRecycleBinException(fullPath);
        }

        // Only possible if the shell broke its promise; it's reported, never hidden.
        throw new IOException($"{fullPath} left its folder but Windows didn't say where it went; look in the Recycle Bin");
    }

    /// <summary>
    /// The shell's error codes in plain words. Copy-engine codes (0x8027xxxx) have no system text, so the common
    /// ones are named here; the rest keep the code so they can be looked up.
    /// </summary>
    internal static Exception Failure(string path, int hresult)
    {
        var name = Path.GetFileName(path);
        return hresult switch
        {
            CopyEngineRecycleForceNuke or CopyEngineRecycleSizeTooBig or CopyEngineRecycleBinNotFound
                => new NoRecycleBinException(path),
            CopyEngineSharingViolationSource or CopyEngineSharingViolationDestination or Win32SharingViolation
                or Win32LockViolation
                => new RecycleFailedException($"{name} is in use by another app, so it stayed where it is; close it and try again", hresult),
            CopyEngineAccessDeniedSource or CopyEngineAccessDeniedDestination or Win32AccessDenied
                => new RecycleFailedException($"Windows didn't allow moving {name} to the Recycle Bin; check its permissions", hresult),
            CopyEnginePathTooDeepSource or CopyEnginePathTooDeepDestination or CopyEngineRecyclePathTooLong
                or Win32FileNameTooLong
                => new RecycleFailedException($"The path of {name} is too long for the Recycle Bin, so it stayed where it is", hresult),
            Win32FileNotFound or Win32PathNotFound or CopyEnginePathNotFoundSource or CopyEnginePathNotFoundDestination
                => new RecycleFailedException($"Couldn't find {name}; it is no longer there", hresult),
            _ => new RecycleFailedException(
                $"Couldn't move {name} to the Recycle Bin (error 0x{hresult:X8}){SystemText(hresult)}", hresult),
        };
    }

    private static string SystemText(int hresult)
    {
        var text = Marshal.GetExceptionForHR(hresult)?.Message;
        return string.IsNullOrWhiteSpace(text) || text.Contains($"0x{hresult:X8}", StringComparison.OrdinalIgnoreCase) ? "" : $": {text}";
    }

    private static string? FileSystemPath(IShellItem item)
    {
        if (item.GetDisplayName(SigdnFileSysPath, out var name) < 0 || name == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(name);
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    /// <summary>Learns where the item went and stops any delete the shell would not recycle.</summary>
    [ComVisible(true)]
    internal sealed class DeleteSink : IFileOperationProgressSink
    {
        public string? RecycledPath { get; private set; }

        public int DeleteResult { get; private set; }

        public bool RefusedPermanentDelete { get; private set; }

        public int PreDeleteItem(uint flags, IShellItem item)
        {
            if ((flags & TsfDeleteRecycleIfPossible) != 0)
            {
                return 0;
            }

            RefusedPermanentDelete = true;
            return ErrorCancelled;
        }

        public int PostDeleteItem(uint flags, IShellItem item, int deleteResult, IShellItem? newlyCreated)
        {
            DeleteResult = deleteResult;
            if (newlyCreated is not null)
            {
                RecycledPath = FileSystemPath(newlyCreated);
                Marshal.ReleaseComObject(newlyCreated);
            }

            return 0;
        }

        public int StartOperations() => 0;

        public int FinishOperations(int result) => 0;

        public int PreRenameItem(uint flags, IShellItem item, string? newName) => 0;

        public int PostRenameItem(uint flags, IShellItem item, string? newName, int renameResult, IShellItem? newlyCreated) => 0;

        public int PreMoveItem(uint flags, IShellItem item, IShellItem destinationFolder, string? newName) => 0;

        public int PostMoveItem(uint flags, IShellItem item, IShellItem destinationFolder, string? newName, int moveResult,
            IShellItem? newlyCreated) => 0;

        public int PreCopyItem(uint flags, IShellItem item, IShellItem destinationFolder, string? newName) => 0;

        public int PostCopyItem(uint flags, IShellItem item, IShellItem destinationFolder, string? newName, int copyResult,
            IShellItem? newlyCreated) => 0;

        public int PreNewItem(uint flags, IShellItem destinationFolder, string? newName) => 0;

        public int PostNewItem(uint flags, IShellItem destinationFolder, string? newName, string? templateName, uint fileAttributes,
            int newResult, IShellItem? newItem) => 0;

        public int UpdateProgress(uint workTotal, uint workSoFar) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInfo
    {
        public uint Size;
        public long TotalBytes;
        public long ItemCount;
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid interfaceId, out IntPtr result);

        [PreserveSig]
        int GetParent(out IShellItem parent);

        [PreserveSig]
        int GetDisplayName(uint form, out IntPtr name);

        [PreserveSig]
        int GetAttributes(uint mask, out uint attributes);

        [PreserveSig]
        int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport]
    [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig]
        int StartOperations();

        [PreserveSig]
        int FinishOperations(int result);

        [PreserveSig]
        int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        [PreserveSig]
        int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int renameResult,
            IShellItem? newlyCreated);

        [PreserveSig]
        int PreMoveItem(uint flags, IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        [PreserveSig]
        int PostMoveItem(uint flags, IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName,
            int moveResult, IShellItem? newlyCreated);

        [PreserveSig]
        int PreCopyItem(uint flags, IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        [PreserveSig]
        int PostCopyItem(uint flags, IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName,
            int copyResult, IShellItem? newlyCreated);

        [PreserveSig]
        int PreDeleteItem(uint flags, IShellItem item);

        [PreserveSig]
        int PostDeleteItem(uint flags, IShellItem item, int deleteResult, IShellItem? newlyCreated);

        [PreserveSig]
        int PreNewItem(uint flags, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName);

        [PreserveSig]
        int PostNewItem(uint flags, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName, uint fileAttributes, int newResult, IShellItem? newItem);

        [PreserveSig]
        int UpdateProgress(uint workTotal, uint workSoFar);

        [PreserveSig]
        int ResetTimer();

        [PreserveSig]
        int PauseTimer();

        [PreserveSig]
        int ResumeTimer();
    }

    /// <summary>Only the members used here are typed; the rest keep their vtable slots.</summary>
    [ComImport]
    [Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IFileOperationProgressSink sink, out uint cookie);

        void Unadvise(uint cookie);

        void SetOperationFlags(uint flags);

        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);

        void SetProgressDialog(IntPtr dialog);

        void SetProperties(IntPtr properties);

        void SetOwnerWindow(IntPtr window);

        void ApplyPropertiesToItem(IShellItem item);

        void ApplyPropertiesToItems(IntPtr items);

        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);

        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);

        void MoveItem(IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);

        void MoveItems(IntPtr items, IShellItem destinationFolder);

        void CopyItem(IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);

        void CopyItems(IntPtr items, IShellItem destinationFolder);

        void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);

        void DeleteItems(IntPtr items);

        void NewItem(IShellItem destinationFolder, uint fileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string templateName, IntPtr sink);

        void PerformOperations();

        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int SHCreateItemFromParsingName(
            string path, IntPtr bindContext, ref Guid interfaceId, out IShellItem item);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int SHQueryRecycleBinW(string rootPath, ref RecycleBinInfo info);
    }
}
