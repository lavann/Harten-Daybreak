using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    private const string Changed = "The network item is no longer available or has changed. Refresh the folder.";
    private const int MaxPathChars = 32 * 1024 * 1024;
    private const FileAttributes Unsafe = FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000 | (FileAttributes)0x100000;

    private static string Native(string path) => IsShare(path)
        ? @"\\?\UNC\" + path[2..] : FileOperations.Native(path);

    // A directory cannot be renamed out from under an operation. Open each
    // component separately before using a child path. Never request a mapping,
    // credentials, elevation or a change in Windows' sharing configuration.
    private sealed class SharePins : IDisposable
    {
        private readonly List<SafeFileHandle> _pins = [];

        internal SafeFileHandle Add(string directory, CancellationToken token)
        {
            string path = Normalize(directory);
            if (!IsShare(path)) throw new ArgumentException("Choose a network folder.");
            int end = Path.GetPathRoot(path)!.Length;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (_pins.Count >= 128) throw new IOException("The network folder is too deep.");
                string part = path[..end];
                var pin = OpenChecked(part, 1, FileShare.ReadWrite, out var info);
                _pins.Add(pin);
                if (!info.Attributes.HasFlag(FileAttributes.Directory)) throw new IOException("Choose a folder.");
                if (end == path.Length) return pin;
                end = path.IndexOf('\\', end + 1);
                if (end < 0) end = path.Length;
            }
        }

        public void Dispose()
        {
            foreach (var pin in _pins) pin.Dispose();
        }
    }

    private static SafeFileHandle OpenChecked(string path, uint access, FileShare share, out Details info)
    {
        string expected = Native(path);
        const uint attributes = 0x80, open = 3, backup = 0x02000000, noLink = 0x00200000, noRecall = 0x00100000;
        var handle = CreateFileW(expected, access | attributes, share, 0, open, backup | noLink | noRecall, 0);
        // Some redirectors accept a share root only with the ending slash.
        if (handle.IsInvalid && Marshal.GetLastPInvokeError() is 2 or 3 or 123 &&
            IsShare(path) && Path.GetPathRoot(path) == path)
        {
            handle.Dispose();
            handle = CreateFileW(expected + "\\", access | attributes, share, 0, open, backup | noLink | noRecall, 0);
        }
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info)) throw Error();
            if ((info.Attributes & Unsafe) != 0) throw new IOException("Links and offline placeholders are unavailable.");
            // SMB can deny a normalized name if the account lacks rights
            // higher in the tree. Use the opened name of the pinned object.
            var buffer = new StringBuilder(expected.Length + 2);
            uint count = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 8);
            if (count == 0 || count >= buffer.Capacity ||
                !buffer.ToString().TrimEnd('\\').Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException(Changed);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static FolderListing List(string directory, CancellationToken token,Action<FileItem>? visit=null,bool showHidden=false,bool permanent=false)
    {
        string folder = Normalize(directory);
        using var pins = new SharePins();
        return ListPinned(pins.Add(folder, token), folder, token,visit,showHidden,permanent);
    }

    // SMB servers commonly expose FILE_ID_BOTH_DIR_INFO even when the
    // 128-bit local inventory format isn't supported. One page per request,
    // without a separate network call for every row.
    internal static FolderListing ListPinned(SafeFileHandle handle, string folder, CancellationToken token,
        Action<FileItem>? visit=null,bool showHidden=false,bool permanent=false)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw Error();
        var items = new List<FileItem>();
        var page = new byte[32 * 1024];
        int skipped = 0, chars = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!ReadDirectory(handle, 10, page, page.Length))
            {
                if (Marshal.GetLastPInvokeError() == 18) return new(folder, items.ToArray(), false, skipped);
                throw Error();
            }
            var rest = page.AsSpan();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!MemoryMarshal.TryRead(rest, out Entry row) ||
                    row.NameLength is <= 0 or > 510 || (row.NameLength & 1) != 0 ||
                    row.NameLength > rest.Length - Entry.Header ||
                    (row.Next != 0 && (row.Next < Entry.Header + row.NameLength || row.Next > rest.Length)))
                    throw new IOException("The server returned an incomplete folder listing.");
                var leaf = MemoryMarshal.Cast<byte, char>(rest.Slice(Entry.Header, row.NameLength));
                if (leaf is not ("." or ".."))
                {
                    if (visit==null && (items.Count == FileBrowser.Limit || skipped >= FileBrowser.Limit ||
                        (chars += folder.Length + leaf.Length + 1) > MaxPathChars))
                        return new(folder, items.ToArray(), true, skipped);
                    string name = leaf.ToString();
                    bool hidden=(row.Attributes&(FileAttributes.Hidden|FileAttributes.System))!=0;
                    if ((row.Attributes&Unsafe)!=0 || (hidden && !permanent && (!showHidden || visit!=null)) || row.Id == 0 ||
                        row.Modified < 0 || row.Modified > DateTime.MaxValue.ToFileTimeUtc() || row.Size < 0 ||
                        name.Contains('\\') || name.Contains('/') || folder.Length + name.Length + 1 > 32758 ||
                        name.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
                        !WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, @"C:\" + name, null, out _, out _))
                        skipped++;
                    else
                    {
                        var item=Row(Path.Join(folder, name), row.Attributes, row.Size, row.Modified, row.Id, info.Volume) with {Hidden=hidden};
                        if(visit==null)items.Add(item);
                        else visit(item);
                    }
                }
                if (row.Next == 0) break;
                rest = rest[row.Next..];
            }
        }
    }

    private static FileItem Row(string path, FileAttributes attributes, long size, long modified, ulong id, uint volume)
    {
        bool directory = attributes.HasFlag(FileAttributes.Directory);
        Span<byte> key = stackalloc byte[16];
        key.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(key, id);
        return new(path, Path.GetFileName(path), directory, directory ? 0 : size, DateTime.FromFileTimeUtc(modified))
            { Volume = volume, FileId = new(key) };
    }

    internal static FileItem Pick(string path)
    {
        string full = Normalize(path);
        if (!IsShare(full) || Path.GetDirectoryName(full) is not { } folder) throw new ArgumentException("Choose an item inside a share.");
        using var pins = new SharePins();
        pins.Add(folder, default);
        using var item = OpenChecked(full, 0, FileShare.ReadWrite, out var info);
        return Inspect(full, info);
    }

    private static FileItem Inspect(string path, Details info,bool includeHidden=false)
    {
        if (FileInventory.ExcludedAttributes(includeHidden?info.Attributes & ~FileAttributes.Hidden:info.Attributes) || info.Id == 0 || info.Size < 0 ||
            info.Modified < 0 || info.Modified > DateTime.MaxValue.ToFileTimeUtc() ||
            (!info.Attributes.HasFlag(FileAttributes.Directory) && info.Links != 1))
            throw new IOException(Changed);
        return Row(path, info.Attributes, info.Size, info.Modified, info.Id, info.Volume);
    }

    internal static bool CheckCurrent(FileItem item, Span<byte> destination, CancellationToken token,
        int maxBytes = FileText.MaxBytes)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            bool read = !destination.IsEmpty;
            if (!item.OnShare || Normalize(item.Path) != item.Path ||
                Path.GetDirectoryName(item.Path) is not { } folder || item.FileId == Guid.Empty ||
                read && (item.IsFolder || destination.Length != item.Size || item.Size > maxBytes)) return false;
            using var pins = new SharePins();
            pins.Add(folder, token);
            using var file = OpenChecked(item.Path, read ? 0x80000000u : 0, read ? FileShare.Read : FileShare.ReadWrite, out var info);
            var current = Inspect(item.Path, info);
            if (item.IsFolder) return item with { ModifiedUtc = current.ModifiedUtc } == current;
            if (current != item) return false;
            if (!read) return true;
            for (int offset = 0; offset < destination.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = RandomAccess.Read(file, destination.Slice(offset, Math.Min(32768, destination.Length - offset)), offset);
                if (count == 0) return false;
                offset += count;
            }
            return GetFileInformationByHandle(file, out info) && Inspect(item.Path, info) == item;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    private static IOException Error() => new(new Win32Exception(Marshal.GetLastPInvokeError()).Message);

    [StructLayout(LayoutKind.Explicit, Size = Header)]
    private struct Entry
    {
        internal const int Header = 104;
        [FieldOffset(0)] internal int Next;
        [FieldOffset(24)] internal long Modified;
        [FieldOffset(40)] internal long Size;
        [FieldOffset(56)] internal FileAttributes Attributes;
        [FieldOffset(60)] internal int NameLength;
        [FieldOffset(96)] internal ulong Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct Details
    {
        [FieldOffset(0)] internal FileAttributes Attributes;
        [FieldOffset(20)] internal long Modified;
        [FieldOffset(28)] internal uint Volume;
        [FieldOffset(32)] internal int SizeHigh;
        [FieldOffset(36)] internal uint SizeLow;
        [FieldOffset(40)] internal uint Links;
        [FieldOffset(44)] internal uint IdHigh;
        [FieldOffset(48)] internal uint IdLow;
        internal readonly ulong Id => (ulong)IdHigh << 32 | IdLow;
        internal readonly long Size => (long)SizeHigh << 32 | SizeLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Details info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint count, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadDirectory(SafeFileHandle handle, int kind, [Out] byte[] page, int size);
}
