using System.Runtime.InteropServices;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// The Windows property system (what Explorer's Details pane shows): <c>System.Keywords</c> ("Tags") and
/// <c>System.Photo.DateTaken</c>. Reads never throw; a file type without a property handler gives nothing back.
/// </summary>
internal static class PropertyStore
{
    private static readonly PropertyKey Keywords = new(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 5);
    private static readonly PropertyKey DateTaken = new(new Guid("14B81DA1-0135-4D31-96D9-6CBFC9671A99"), 36867);

    private const ushort VtFileTime = 64;
    private const ushort VtLpwstr = 31;
    private const ushort VtVector = 0x1000;

    public static IReadOnlyList<string> ReadKeywords(string path)
    {
        var keywords = Read<List<string>>(path, Keywords, ReadStringVector);
        return keywords ?? [];
    }

    public static DateTimeOffset? ReadDateTaken(string path) => Read<DateTimeOffset?>(path, DateTaken, ReadFileTime);

    /// <summary>
    /// Saves <c>System.Keywords</c> into the file itself. Returns false when the file type can't hold it
    /// (for example <c>.txt</c>) or the save failed; the file is then left as it was.
    /// </summary>
    public static bool TryWriteKeywords(string path, IReadOnlyList<string> keywords)
    {
        var store = Open(path, GetPropertyStoreFlags.ReadWrite);
        if (store is null)
        {
            return false;
        }

        var value = default(PropVariant);
        try
        {
            string[] items = [.. keywords];
            if (NativeMethods.InitPropVariantFromStringVector(items, (uint)items.Length, out value) < 0)
            {
                return false;
            }
            var key = Keywords;
            return store.SetValue(ref key, ref value) >= 0 && store.Commit() >= 0;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            _ = NativeMethods.PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    private static T? Read<T>(string path, PropertyKey key, Func<PropVariant, T?> convert)
    {
        var store = Open(path, GetPropertyStoreFlags.Default);
        if (store is null)
        {
            return default;
        }

        var value = default(PropVariant);
        try
        {
            return store.GetValue(ref key, out value) >= 0 ? convert(value) : default;
        }
        catch (COMException)
        {
            return default;
        }
        finally
        {
            _ = NativeMethods.PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    private static IPropertyStore? Open(string path, GetPropertyStoreFlags flags)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return null;
        }

        var interfaceId = typeof(IPropertyStore).GUID;
        try
        {
            var result = NativeMethods.SHGetPropertyStoreFromParsingName(
                Path.GetFullPath(path), IntPtr.Zero, flags, ref interfaceId, out var store);
            return result >= 0 ? store : null;
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            return null;
        }
    }

    private static List<string>? ReadStringVector(PropVariant value)
    {
        if (value.Type != (VtVector | VtLpwstr))
        {
            return null;
        }

        // CALPWSTR: a count followed by a pointer to that many string pointers.
        var count = (int)(uint)(value.First.ToInt64() & 0xFFFFFFFF);
        var strings = new List<string>(count);
        for (var index = 0; index < count; index++)
        {
            var text = Marshal.PtrToStringUni(Marshal.ReadIntPtr(value.Second, index * IntPtr.Size));
            if (!string.IsNullOrEmpty(text))
            {
                strings.Add(text);
            }
        }
        return strings;
    }

    private static DateTimeOffset? ReadFileTime(PropVariant value)
    {
        if (value.Type != VtFileTime)
        {
            return null;
        }

        var fileTime = IntPtr.Size == 8
            ? value.First.ToInt64()
            : ((long)(uint)value.Second.ToInt32() << 32) | (uint)value.First.ToInt32();
        return fileTime > 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : null;
    }

    private enum GetPropertyStoreFlags
    {
        Default = 0,
        ReadWrite = 2,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        public readonly Guid FormatId = formatId;
        public readonly uint PropertyId = propertyId;
    }

    /// <summary>
    /// PROPVARIANT: a type tag, three reserved words, then a union of two pointer-sized fields (24 bytes on
    /// 64-bit). Only the FILETIME and string-vector shapes are read here.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr First;
        public IntPtr Second;
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);

        [PreserveSig]
        int SetValue(ref PropertyKey key, ref PropVariant value);

        [PreserveSig]
        int Commit();
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int SHGetPropertyStoreFromParsingName(
            string path, IntPtr bindContext, GetPropertyStoreFlags flags, ref Guid interfaceId, out IPropertyStore store);

        [DllImport("propsys.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int InitPropVariantFromStringVector(
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] strings, uint count, out PropVariant value);

        [DllImport("ole32.dll", ExactSpelling = true)]
        public static extern int PropVariantClear(ref PropVariant value);
    }
}
