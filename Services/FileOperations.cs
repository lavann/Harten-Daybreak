using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Daybreak;

// Local, single-item primitives. The batch layer handles recursive plans,
// the recycle operation and history. Targets are always exclusive.
internal static partial class FileOperations
{
    private const FileAttributes Unsafe = FileAttributes.Device | FileAttributes.ReparsePoint |
        FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000 | (FileAttributes)0x100000;
    private const uint ReadAttributes = 0x80, ReadData = 1, RenameAccess = 0x10000;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000, NoRecall = 0x00100000;
    private const string Changed = "The item changed or is no longer available. Refresh and select it again.";

    internal static string CreateFolder(string directory, string name)
    {
        directory = FileBrowser.Normalize(directory);
        string target = Child(directory, name);
        using var pins = new DirectoryPins();
        pins.Add(directory);
        // Unlike Directory.CreateDirectory, atomically reject an existing name.
        if (!CreateDirectoryW(Native(target), 0)) throw Failure();
        return target;
    }

    internal static string Rename(FileItem item, string name) =>
        Relocate(item, Parent(item), name).Path;

    internal static string Move(FileItem item, string destinationFolder) =>
        Relocate(item, destinationFolder, item.Name).Path;

    // A FAT rename may allocate a new directory slot. Obtain its new ID
    // through the original open handle and verify the destination against
    // that exact result before publishing a new row or recording an undo.
    internal static FileItem Relocate(FileItem item, string directory, string name)
    {
        string target = Transfer(item, directory, name, false, out var after);
        var moved = Pick(target);
        if (moved.Volume != after.Volume || moved.FileId != after.Id || moved.LegacyId != after.Legacy ||
            moved.IsFolder != item.IsFolder || item.Volume != moved.Volume ||
            (!item.LegacyId && moved.FileId != item.FileId)) throw new IOException("Moved item could not be verified.");
        return moved;
    }

    internal static string Copy(FileItem item, string destinationFolder) =>
        Transfer(item, destinationFolder, item.Name, true, out _);

    internal static string Copy(FileItem item, string destinationFolder, CancellationToken token) =>
        Transfer(item, destinationFolder, item.Name, true, out _, token);

    internal static string CopyAs(FileItem item,string folder,string name,CancellationToken token) =>
        Transfer(item,folder,name,true,out _,token);

    private static string Parent(FileItem item)
    {
        string source = FileBrowser.Normalize(item.Path);
        if (item.FileId == Guid.Empty || source.Length <= 3 || Path.GetFileName(source) != item.Name ||
            !source.Equals(item.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Changed);
        return Path.GetDirectoryName(source)!;
    }

    internal static string Child(string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a single file or folder name.");
        string path = Path.Join(directory, name);
        // Share the browser's checks for reserved devices, dot segments and ambiguous names.
        if (FileBrowser.Normalize(path) != path) throw new ArgumentException("Choose another name.");
        return path;
    }

    private static Basic Verify(SafeFileHandle source, FileItem item,bool includeHidden=false)
    {
        var basic = Check(source, item.Path, item.IsFolder);
        if (FileInventory.ExcludedAttributes(includeHidden?basic.Attributes & ~FileAttributes.Hidden:basic.Attributes) ||
            !LocalFileId.TryRead(source, out var identity) ||
            identity.Id != item.FileId || identity.Volume != item.Volume || identity.Legacy != item.LegacyId ||
            basic.Modified != item.ModifiedUtc.ToFileTimeUtc() ||
            !ReadStandard(source, 1, out var standard, Marshal.SizeOf<Standard>()) ||
            standard.DeletePending != 0 || (!item.IsFolder && (standard.Links != 1 || standard.Size != item.Size)))
            throw new InvalidOperationException(Changed);
        return basic;
    }

    // Explicit selections are independent of recursive search roots. As with
    // mutations, revalidate the exact object and reject linked or stale rows.
    internal static bool CheckCurrent(FileItem item, Span<byte> destination, CancellationToken token,
        int maxBytes = FileText.MaxBytes)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            bool read = !destination.IsEmpty;
            if (read && (item.IsFolder || destination.Length != item.Size || item.Size > maxBytes))
                return false;
            using var pins = new DirectoryPins();
            pins.Add(Parent(item));
            using var source = Open(item.Path, read ? ReadData : 0, read ? FileShare.Read : FileShare.ReadWrite);
            Verify(source, item);
            if (!read) return true;
            for (int offset = 0; offset < destination.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = RandomAccess.Read(source, destination.Slice(offset, Math.Min(32768, destination.Length - offset)), offset);
                if (count == 0) return false;
                offset += count;
            }
            Verify(source, item);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    private static string Transfer(FileItem item, string destinationFolder, string name, bool copy,
        out LocalFileId after, CancellationToken token = default)
    {
        after = default;
        string parent = Parent(item);
        string directory = FileBrowser.Normalize(destinationFolder);
        string target = Child(directory, name);
        if (copy && item.IsFolder) throw new InvalidOperationException("Choose a single file to copy.");
        if (!copy && parent[0] != directory[0])
            throw new InvalidOperationException("Move within one drive or use Copy for a file.");
        if (target == item.Path) throw new IOException("The item is already here.");
        if (item.IsFolder && target.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A folder cannot be moved inside itself.");

        using var pins = new DirectoryPins();
        pins.Add(parent);
        if (directory != parent) pins.Add(directory);
        using var source = Open(item.Path, copy ? ReadData : RenameAccess, FileShare.Read);
        var basic = Verify(source, item);

        if (copy)
        {
            // Preserve streams and metadata. The pinned source cannot be renamed
            // or written while Windows copies it. Never follow a destination link.
            const uint failIfExists = 1, copySymlink = 0x800;
            token.ThrowIfCancellationRequested();
            CopyProgress? progress = token.CanBeCanceled ? (_, _, _, _, _, _, _, _, _) =>
                token.IsCancellationRequested ? 1u : 0u : null;
            if (!CopyFileExW(Native(item.Path), Native(target), progress, 0, 0, failIfExists | copySymlink))
            {
                token.ThrowIfCancellationRequested();
                throw Failure();
            }
        }
        else
        {
            if ((basic.Attributes & FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException("This item is read-only.");
            // FILE_RENAME_INFO with ReplaceIfExists = FALSE and RootDirectory = NULL.
            // Rename the exact verified handle rather than looking up the source again.
            string path = Native(target);
            int lengthOffset = 2 * IntPtr.Size, start = lengthOffset + sizeof(int);
            byte[] rename = new byte[start + (path.Length + 1) * sizeof(char)];
            BitConverter.TryWriteBytes(rename.AsSpan(lengthOffset), path.Length * sizeof(char));
            MemoryMarshal.AsBytes(path.AsSpan()).CopyTo(rename.AsSpan(start));
            if (!SetFileInformationByHandle(source, 3, rename, rename.Length)) throw Failure();
            if (!LocalFileId.TryRead(source, out after)) throw new IOException("The new file identity is unavailable. Refresh the folder.");
        }
        return target;
    }

    internal static string Native(string path) => @"\\?\" + path;

    // Hold each ancestor without FILE_SHARE_DELETE so a rename cannot
    // substitute a different directory between validation and the action.
    internal sealed class DirectoryPins : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = [];

        internal void Add(string directory)
        {
            if (!FileBrowser.Local(new DriveInfo(directory[..3]).DriveType))
                throw new InvalidOperationException("Choose a local drive.");
            int end = 3;
            while (true)
            {
                string path = directory[..end];
                // Attribute-only opens do not take part in sharing checks.
                // FILE_LIST_DIRECTORY has the same value as FILE_READ_DATA.
                var handle = Open(path, ReadData, FileShare.ReadWrite);
                _handles.Add(handle);
                Check(handle, path, true);
                if (end == directory.Length) return;
                end = directory.IndexOf('\\', end + 1);
                if (end < 0) end = directory.Length;
            }
        }

        public void Dispose()
        {
            foreach (var handle in _handles) handle.Dispose();
        }
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share)
    {
        var handle = CreateFileW(Native(path), access | ReadAttributes, share, 0, 3,
            BackupSemantics | OpenReparsePoint | NoRecall, 0);
        if (!handle.IsInvalid) return handle;
        var error = Failure();
        handle.Dispose();
        throw error;
    }

    private static Basic Check(SafeFileHandle handle, string path, bool folder)
    {
        if (!ReadBasic(handle, 0, out var basic, Marshal.SizeOf<Basic>())) throw Failure();
        if ((basic.Attributes & Unsafe) != 0 || basic.Attributes.HasFlag(FileAttributes.Directory) != folder)
            throw new InvalidOperationException("Choose a local item without links or cloud placeholders.");
        string expected = Native(path);
        var actual = new StringBuilder(expected.Length + 1);
        if (GetFinalPathNameByHandleW(handle, actual, (uint)actual.Capacity, 0) != expected.Length ||
            !expected.Equals(actual.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Changed);
        return basic;
    }

    private static Exception Failure()
    {
        int code = Marshal.GetLastPInvokeError();
        var error = new Win32Exception(code);
        return code switch
        {
            5 => new UnauthorizedAccessException("Access denied. Check permissions and read-only status.", error),
            80 or 183 => new IOException("That name already exists. Choose another name.", error),
            32 or 33 => new IOException("The item is in use. Close it and try again.", error),
            _ => new IOException(error.Message, error)
        };
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Basic
    {
        [FieldOffset(16)] public long Modified;
        [FieldOffset(32)] public FileAttributes Attributes;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Standard
    {
        [FieldOffset(8)] public long Size;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public byte DeletePending;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint count, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadBasic(SafeFileHandle handle, int kind, out Basic basic, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadStandard(SafeFileHandle handle, int kind, out Standard standard, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] data, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, nint security);
    private delegate uint CopyProgress(long total, long transferred, long stream, long done,
        uint number, uint reason, nint input, nint output, nint data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CopyFileExW(string source, string target, CopyProgress? callback, nint data, nint cancel, uint flags);
}
