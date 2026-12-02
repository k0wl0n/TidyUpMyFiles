using System.Runtime.InteropServices;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Trash;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// The person's Recycle Bin, read through the shell's Recycle Bin folder (all drives), with each item's original
/// place, date deleted and size. No special permission is needed.
/// </summary>
public sealed class RecycleBinListing : ITrashListing
{
    private const uint SigdnFileSysPath = 0x8005_8000;
    private const int KnownFolderDefault = 0;

    private static readonly Guid RecycleBinFolderId = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
    private static readonly Guid EnumItemsHandlerId = new("94F60519-2850-4924-AA5A-D15E84868039");

    private static readonly Guid DisplacedProperties = new("9B174B33-40FF-11D2-A27E-00C04FC30871");
    private static readonly PropertyKey DisplacedFrom = new(DisplacedProperties, 2);
    private static readonly PropertyKey DateDeleted = new(DisplacedProperties, 3);
    private static readonly PropertyKey Size = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 12);
    private static readonly PropertyKey FileName = new(new Guid("41CF5AE0-F75A-4806-BD87-59C7D9248EB9"), 100);

    private readonly Func<string, string> canonicalize;

    public RecycleBinListing()
        : this(PathTools.Canonical)
    {
    }

    /// <param name="canonicalize">Resolves links in a folder path; tests swap it to fake a linked bin folder.</param>
    internal RecycleBinListing(Func<string, string> canonicalize)
    {
        this.canonicalize = canonicalize;
    }

    public IReadOnlyList<TrashItem> Scan() => StaThread.Run("TidyUpMyFiles Recycle Bin listing", ScanOnThisThread);

    public void Remove(TrashItem item)
    {
        var refusal = new IOException($"{item.Path} is not an item in the Recycle Bin, so it was left alone");
        var recycled = RecycleBinPaths.ValidatedItem(item.Path, canonicalize) ?? throw refusal;
        var index = RecycleBinPaths.ExactIndex(RecycleBinPaths.IndexFileOf(recycled)) ?? throw refusal;

        // The only permanent removal in the app: the person chose these Recycle Bin items and pressed "Empty".
        TrashFiles.DeleteForGood(recycled);
        if (File.Exists(index))
        {
            File.Delete(index);
        }
    }

    private static List<TrashItem> ScanOnThisThread()
    {
        var folderId = RecycleBinFolderId;
        var itemInterface = typeof(IShellItem2).GUID;
        Marshal.ThrowExceptionForHR(
            NativeMethods.SHGetKnownFolderItem(ref folderId, KnownFolderDefault, IntPtr.Zero, ref itemInterface, out var bin));
        IEnumShellItems? enumerator = null;
        try
        {
            var handlerId = EnumItemsHandlerId;
            var enumInterface = typeof(IEnumShellItems).GUID;
            Marshal.ThrowExceptionForHR(bin.BindToHandler(IntPtr.Zero, ref handlerId, ref enumInterface, out var enumPointer));
            try
            {
                enumerator = (IEnumShellItems)Marshal.GetObjectForIUnknown(enumPointer);
            }
            finally
            {
                Marshal.Release(enumPointer);
            }

            List<TrashItem> items = [];
            while (enumerator.Next(1, out var shellItem, out var fetched) == 0 && fetched == 1)
            {
                try
                {
                    if (Read(shellItem) is { } item)
                    {
                        items.Add(item);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(shellItem);
                }
            }

            return items;
        }
        finally
        {
            if (enumerator is not null)
            {
                Marshal.ReleaseComObject(enumerator);
            }

            Marshal.ReleaseComObject(bin);
        }
    }

    private static TrashItem? Read(IShellItem2 shellItem)
    {
        if (DisplayName(shellItem, SigdnFileSysPath) is not { } path)
        {
            return null;
        }

        var originalFolder = StringProperty(shellItem, DisplacedFrom);
        var originalName = StringProperty(shellItem, FileName);
        var originalPath = originalFolder is null || originalName is null ? null : Path.Combine(originalFolder, originalName);

        var dateDeleted = DateDeleted;
        var trashedAt = shellItem.GetFileTime(ref dateDeleted, out var fileTime) >= 0
            ? DateTimeOffset.FromFileTime(fileTime)
            : DateTimeOffset.Now; // Unknown: counted as just deleted, so it is never removed for its age.

        var sizeKey = Size;
        var size = !Directory.Exists(path) && shellItem.GetUInt64(ref sizeKey, out var bytes) >= 0
            ? (long)Math.Min(bytes, long.MaxValue)
            : TrashFiles.SizeOf(path);

        return new TrashItem(path, originalPath, trashedAt, size);
    }

    private static string? DisplayName(IShellItem2 shellItem, uint form)
    {
        if (shellItem.GetDisplayName(form, out var name) < 0 || name == IntPtr.Zero)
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

    private static string? StringProperty(IShellItem2 shellItem, PropertyKey key)
    {
        if (shellItem.GetString(ref key, out var value) < 0 || value == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(value) is { Length: > 0 } text ? text : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(value);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        public readonly Guid FormatId = formatId;
        public readonly uint PropertyId = propertyId;
    }

    /// <summary>IShellItem's methods first, then IShellItem2's, in vtable order; only the ones used here are typed.</summary>
    [ComImport]
    [Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        [PreserveSig]
        int BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid interfaceId, out IntPtr result);

        [PreserveSig]
        int GetParent(out IntPtr parent);

        [PreserveSig]
        int GetDisplayName(uint form, out IntPtr name);

        [PreserveSig]
        int GetAttributes(uint mask, out uint attributes);

        [PreserveSig]
        int Compare(IntPtr other, uint hint, out int order);

        [PreserveSig]
        int GetPropertyStore(int flags, ref Guid interfaceId, out IntPtr store);

        [PreserveSig]
        int GetPropertyStoreWithCreateObject(int flags, IntPtr createObject, ref Guid interfaceId, out IntPtr store);

        [PreserveSig]
        int GetPropertyStoreForKeys(IntPtr keys, uint count, int flags, ref Guid interfaceId, out IntPtr store);

        [PreserveSig]
        int GetPropertyDescriptionList(ref PropertyKey key, ref Guid interfaceId, out IntPtr list);

        [PreserveSig]
        int Update(IntPtr bindContext);

        [PreserveSig]
        int GetProperty(ref PropertyKey key, IntPtr value);

        [PreserveSig]
        int GetCLSID(ref PropertyKey key, out Guid classId);

        [PreserveSig]
        int GetFileTime(ref PropertyKey key, out long fileTime);

        [PreserveSig]
        int GetInt32(ref PropertyKey key, out int value);

        [PreserveSig]
        int GetString(ref PropertyKey key, out IntPtr value);

        [PreserveSig]
        int GetUInt32(ref PropertyKey key, out uint value);

        [PreserveSig]
        int GetUInt64(ref PropertyKey key, out ulong value);

        [PreserveSig]
        int GetBool(ref PropertyKey key, out int value);
    }

    [ComImport]
    [Guid("70629033-E363-4A28-A567-0DB78006E6D7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint count, out IShellItem2 item, out uint fetched);

        [PreserveSig]
        int Skip(uint count);

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int Clone(out IntPtr copy);
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", ExactSpelling = true)]
        public static extern int SHGetKnownFolderItem(
            ref Guid folderId, int flags, IntPtr token, ref Guid interfaceId, out IShellItem2 item);
    }
}
