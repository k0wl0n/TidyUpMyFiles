using System.Runtime.InteropServices;
using System.Text;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>API keys live only in Windows Credential Manager, never in settings files.</summary>
public static class CredentialStore
{
    private const string DefaultPrefix = "TidyUpMyFiles AI";
    private const string UserName = "TidyUpMyFiles";
    private const uint GenericType = 1;
    private const uint PersistLocalMachine = 2;

    /// <summary>Windows Credential Manager keeps at most 2560 bytes per entry; keys are stored as UTF-16.</summary>
    public const int MaxKeyLength = 1280;

    public static string? Read(AIProviderKind kind) => Read(kind, DefaultPrefix);

    /// <summary>Returns false when Windows refuses the entry (for example a key that is too long).</summary>
    public static bool Save(AIProviderKind kind, string key) => Save(kind, key, DefaultPrefix);

    public static void Delete(AIProviderKind kind) => Delete(kind, DefaultPrefix);

    // The prefix is injectable so tests never touch a real key.
    internal static string? Read(AIProviderKind kind, string prefix)
    {
        if (!NativeMethods.CredReadW(Target(kind, prefix), GenericType, 0, out var handle))
        {
            return null;
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(handle);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return null;
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            try
            {
                return Encoding.Unicode.GetString(bytes);
            }
            finally
            {
                Array.Clear(bytes);
            }
        }
        finally
        {
            NativeMethods.CredFree(handle);
        }
    }

    internal static bool Save(AIProviderKind kind, string key, string prefix)
    {
        if (string.IsNullOrEmpty(key))
        {
            Delete(kind, prefix);
            return true;
        }

        // Nothing is removed first: CredWrite replaces the old entry only when the new one is accepted.
        if (key.Length > MaxKeyLength)
        {
            return false;
        }

        var bytes = Encoding.Unicode.GetBytes(key);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        var target = Marshal.StringToHGlobalUni(Target(kind, prefix));
        var user = Marshal.StringToHGlobalUni(UserName);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = GenericType,
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = PersistLocalMachine,
                UserName = user,
            };
            return NativeMethods.CredWriteW(ref credential, 0);
        }
        finally
        {
            Array.Clear(bytes);
            for (var offset = 0; offset < bytes.Length; offset++)
            {
                Marshal.WriteByte(blob, offset, 0);
            }

            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(user);
        }
    }

    internal static void Delete(AIProviderKind kind, string prefix)
    {
        // A missing entry is fine; a stuck one is replaced on the next save.
        _ = NativeMethods.CredDeleteW(Target(kind, prefix), GenericType, 0);
    }

    private static string Target(AIProviderKind kind, string prefix) => $"{prefix}/{kind.ToString().ToLowerInvariant()}";

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CredWriteW(ref Credential credential, uint flags);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CredDeleteW(string target, uint type, uint flags);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        public static extern void CredFree(IntPtr buffer);
    }
}
