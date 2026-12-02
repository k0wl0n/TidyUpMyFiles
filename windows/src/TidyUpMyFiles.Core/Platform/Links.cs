using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>Recreates symbolic links and directory junctions as links, so copies never walk into them.</summary>
internal static class Links
{
    private const uint MountPointTag = 0xA000_0003;
    private const uint SetReparsePoint = 0x0009_00A4;
    private const uint GenericWrite = 0x4000_0000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x0200_0000;
    private const uint OpenReparsePoint = 0x0020_0000;

    /// <summary>
    /// Makes <paramref name="linkPath"/> point where <paramref name="original"/> points. Folder links to a full local
    /// path become junctions (no special rights needed); others become symbolic links, which Windows may refuse.
    /// </summary>
    public static void CopyLink(FileSystemInfo original, string linkPath)
    {
        var target = original.LinkTarget ?? throw new IOException($"{original.FullName} is not a link");
        if (original is not DirectoryInfo)
        {
            File.CreateSymbolicLink(linkPath, target);
            return;
        }

        var isLocalFullPath = Path.IsPathFullyQualified(target) && !target.StartsWith(@"\\", StringComparison.Ordinal);
        if (isLocalFullPath)
        {
            CreateJunction(linkPath, target);
        }
        else
        {
            Directory.CreateSymbolicLink(linkPath, target);
        }
    }

    /// <param name="setReparsePoint">Replaces the call that turns the new folder into a link. A seam for tests.</param>
    public static void CreateJunction(string linkPath, string target, Action<SafeFileHandle, byte[]>? setReparsePoint = null)
    {
        // CreateDirectoryW fails if anything is already there, so the folder below is certainly the one made here.
        if (!NativeMethods.CreateDirectoryW(PathTools.ExtendedLength(linkPath), IntPtr.Zero))
        {
            throw new IOException($"Couldn't make the link {linkPath}", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        try
        {
            using var handle = NativeMethods.CreateFileW(PathTools.ExtendedLength(linkPath), GenericWrite, 0, IntPtr.Zero, OpenExisting,
                BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                throw new IOException($"Couldn't make the link {linkPath}", new Win32Exception(Marshal.GetLastWin32Error()));
            }

            (setReparsePoint ?? SetMountPoint)(handle, MountPointBuffer(Path.GetFullPath(target)));
        }
        catch
        {
            // The folder this call made is removed only while it is still empty; anything else stays.
            if (Directory.Exists(linkPath) && !Directory.EnumerateFileSystemEntries(linkPath).Any())
            {
                Directory.Delete(linkPath);
            }

            throw;
        }
    }

    private static void SetMountPoint(SafeFileHandle handle, byte[] buffer)
    {
        if (!NativeMethods.DeviceIoControl(handle, SetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
        {
            throw new IOException("Couldn't make the link", new Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    /// <summary>REPARSE_DATA_BUFFER for a mount point: tag, sizes, then "\??\target" and the printable target, each null-terminated.</summary>
    private static byte[] MountPointBuffer(string target)
    {
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);
        var dataLength = 8 + substitute.Length + 2 + print.Length + 2;
        var buffer = new byte[8 + dataLength];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), MountPointTag);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), (ushort)dataLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)substitute.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), (ushort)(substitute.Length + 2));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), (ushort)print.Length);
        substitute.CopyTo(buffer, 16);
        print.CopyTo(buffer, 16 + substitute.Length + 2);
        return buffer;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateDirectoryW(string path, IntPtr security);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize,
            IntPtr output, int outputSize, out int returned, IntPtr overlapped);
    }
}
