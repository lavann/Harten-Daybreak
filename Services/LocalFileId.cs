using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Daybreak;

// Use the same identity scheme for a directory page and a later handle check.
// Native FILE_ID_INFO remains authoritative on NTFS and ReFS. A FAT directory
// slot is reusable, so pair its 64-bit index with the original creation time.
internal readonly record struct LocalFileId(ulong Volume, Guid Id, bool Legacy)
{
    internal int DirectoryClass => Legacy ? 10 : 19; // FileIdBothDirectoryInfo / FileIdExtdDirectoryInfo

    internal static Guid FromIndex(ulong index, long creation)
    {
        if (index == 0 || creation < 0) return Guid.Empty;
        Span<byte> key = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(key, index);
        BinaryPrimitives.WriteInt64LittleEndian(key[8..], creation);
        return new Guid(key);
    }

    internal static bool TryRead(SafeFileHandle handle, out LocalFileId identity, bool driveRoot = false)
    {
        identity = default;
        if (handle.IsInvalid) return false;
        if (ReadExtended(handle, 18, out var full, Marshal.SizeOf<Extended>()))
        {
            if (full.Id == Guid.Empty) return false;
            identity = new(full.Volume, full.Id, false);
            return true;
        }
        // Never reinterpret access errors or unavailable network providers
        // as missing 128-bit support. Confirm the format on the open volume.
        if (Marshal.GetLastPInvokeError() is not (1 or 50 or 87)) return false;
        var format = new StringBuilder(32);
        if (!GetVolumeInformationByHandleW(handle, 0, 0, out var serial, out _, out _, format, format.Capacity) ||
            !FatVolume(format.ToString()) || !GetFileInformationByHandle(handle, out var shortId) ||
            shortId.Volume != serial) return false;

        var id = FromIndex(((ulong)shortId.High << 32) | shortId.Low, shortId.Creation);
        // The root of exFAT has no parent directory entry. Its own zero
        // index is valid only for listing that checked root, never a child.
        if (id == Guid.Empty && !(driveRoot && shortId.High == 0 && shortId.Low == 0 &&
            shortId.Attributes.HasFlag(FileAttributes.Directory))) return false;
        identity = new(shortId.Volume, id, true);
        return true;
    }

    internal static bool FatVolume(string format) =>
        format.Equals("exFAT", StringComparison.OrdinalIgnoreCase) ||
        format.Equals("FAT32", StringComparison.OrdinalIgnoreCase) ||
        format.Equals("FAT", StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct Extended { internal ulong Volume; internal Guid Id; }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct LegacyInfo
    {
        [FieldOffset(0)] internal FileAttributes Attributes;
        [FieldOffset(4)] internal long Creation;
        [FieldOffset(28)] internal uint Volume;
        [FieldOffset(44)] internal uint High;
        [FieldOffset(48)] internal uint Low;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadExtended(SafeFileHandle handle, int kind, out Extended id, int size);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out LegacyInfo info);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle handle, nint label, int length,
        out uint serial, out uint componentLimit, out uint flags, StringBuilder format, int size);
}
