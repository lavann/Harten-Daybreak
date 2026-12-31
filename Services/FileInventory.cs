using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;

namespace Daybreak;

internal sealed record SearchFile(string Root, string FullPath, DateTimeOffset Modified, long Size)
{
    public string Name => Path.GetFileName(FullPath);
    // In-memory metadata only. Same path, date and length do not prove this is still the same file.
    internal ulong Volume { get; init; }
    internal Guid FileId { get; init; }
}

internal sealed record FileInventoryResult(IReadOnlyList<SearchFile> Files, int Skipped, bool Truncated)
{
    public int Excluded { get; init; }
    internal int PathChars { get; init; }
    internal int Entries { get; init; }
    internal IReadOnlySet<string> Directories { get; init; } = new HashSet<string>();
}

internal static partial class FileInventory
{
    internal const int MaxFiles = 100_000, MaxDepth = 24;
    private const int MaxRoots = 32, MaxExclusions = 128, MaxEntries = 300_000, MaxDirectories = 50_000;
    private const int MaxPathChars = 32 * 1024 * 1024;
    private const FileAttributes Remote = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000 | (FileAttributes)0x100000; // recall on open/data, unpinned
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "build", "dist", "out", "artifacts", "target", "packages", "vendor",
        "node_modules", "coverage", "venv", "__pycache__", "bower_components", "generated", "TestResults", "CMakeFiles"
    };
    private static readonly SearchValues<char> InvalidChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    internal static bool ExcludedDirectory(string name) => name.StartsWith('.') || Ignored.Contains(name);

    internal static bool ExcludedAttributes(FileAttributes attributes) =>
        (attributes & (Remote | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Device)) != 0;

    private static string? Normalise(string path) =>
        WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, path, null, out var target, out _) && target!.Value.Length > 3
            ? target.Value : null;

    private static bool Inside(string path, string root) => path.Length > root.Length && path[root.Length] == '\\' &&
        path.StartsWith(root, StringComparison.OrdinalIgnoreCase);

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or SecurityException;

    internal static bool SafeRoot(string path)
    {
        try
        {
            if (Normalise(path) is not { } root || new DriveInfo(root[..3]).DriveType != DriveType.Fixed ||
                ExcludedDirectory(Path.GetFileName(root))) return false;
            // Check each component before touching its child, including ancestors above the selected root.
            for (int end = 3; end < root.Length;)
            {
                var attr = File.GetAttributes(root[..end]);
                if ((attr & (Remote | FileAttributes.Directory)) != FileAttributes.Directory) return false;
                end = root.IndexOf('\\', end + 1);
                if (end < 0) break;
            }
            var attributes = File.GetAttributes(root);
            return attributes.HasFlag(FileAttributes.Directory) && !ExcludedAttributes(attributes);
        }
        catch (Exception e) when (Unavailable(e)) { return false; }
    }

    private static HashSet<string>? Exclusions(IReadOnlyList<string>? excluded)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (excluded == null) return result;
        if (excluded.Count > MaxExclusions) return null;
        foreach (var path in excluded)
        {
            if (Normalise(path) is not { } value) return null;
            result.Add(value);
        }
        return result;
    }

    private static bool Blocked(string path, HashSet<string> exclusions)
    {
        foreach (string item in exclusions)
            if (path.Equals(item, StringComparison.OrdinalIgnoreCase) || Inside(path, item)) return true;
        return false;
    }

    internal static FileInventoryResult Scan(IReadOnlyList<string> roots, CancellationToken token,
        IReadOnlyList<string>? excluded = null) => ScanBounded(roots, token, excluded, MaxFiles);

    internal static FileInventoryResult ScanBounded(IReadOnlyList<string> roots, CancellationToken token,
        IReadOnlyList<string>? excluded, int fileLimit)
    {
        token.ThrowIfCancellationRequested();
        if (Exclusions(excluded) is not { } exclusions) return new([], 1, false);
        var scan = new Survey(token, exclusions, Math.Clamp(fileLimit, 1, MaxFiles));
        return scan.Run(roots);
    }

    private sealed class Survey(CancellationToken token, HashSet<string> exclusions, int limit)
    {
        private readonly record struct Folder(string Path, int Depth, Guid Id);
        private readonly List<SearchFile> _files = [];
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly byte[] _page = new byte[16 * 1024];
        private readonly char[] _finalName = new char[32772];
        private int _skipped, _excluded, _entries, _chars;
        private bool _truncated, _stop;

        internal FileInventoryResult Run(IReadOnlyList<string> roots)
        {
            // Reserve every explicit root before visiting children. A nested root gets its own turn.
            var cursors = new List<IEnumerator<bool>>();
            _truncated = roots.Count > MaxRoots;
            try
            {
                for (int i = 0; i < Math.Min(roots.Count, MaxRoots); i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (Normalise(roots[i]) is not { } root) { _skipped++; continue; }
                    if (Blocked(root, exclusions)) { _excluded++; continue; }
                    if (!SafeRoot(root)) { _skipped++; continue; }
                    if (_seen.Add(root)) cursors.Add(Walk(root).GetEnumerator());
                }
                // One native metadata page per root per turn, even in a very large flat directory.
                while (cursors.Count > 0 && !_stop)
                {
                    for (int i = 0; i < cursors.Count && !_stop;)
                    {
                        token.ThrowIfCancellationRequested();
                        if (cursors[i].MoveNext()) { i++; continue; }
                        cursors[i].Dispose();
                        cursors.RemoveAt(i);
                    }
                }
            }
            finally { foreach (var cursor in cursors) cursor.Dispose(); }
            token.ThrowIfCancellationRequested();
            return new(_files, _skipped, _truncated) { Excluded = _excluded, PathChars = _chars, Entries = _entries,
                Directories = _seen };
        }

        private IEnumerable<bool> Walk(string root)
        {
            var pending = new Queue<Folder>();
            pending.Enqueue(new(root, 0, Guid.Empty));
            ulong? volume = null;
            while (pending.TryDequeue(out var folder))
            {
                token.ThrowIfCancellationRequested();
                using var handle = Open(folder.Path, directory: true);
                if (!Identify(handle, folder.Path, _finalName, out var identity, out var basic) ||
                    !basic.Attributes.HasFlag(FileAttributes.Directory) ||
                    (volume.HasValue && (volume != identity.Volume || folder.Id != identity.Id)))
                {
                    _skipped++;
                    yield return true;
                    continue;
                }
                volume = identity.Volume;
                while (true)
                {
                    if (!ReadDirectory(handle, identity.DirectoryClass, _page, _page.Length))
                    {
                        if (Marshal.GetLastPInvokeError() != 18) _skipped++; // ERROR_NO_MORE_FILES
                        break;
                    }
                    if (!Consume(root, folder, pending, identity)) break;
                    yield return true;
                    token.ThrowIfCancellationRequested();
                }
                if (_stop) yield break;
                yield return true;
            }
        }

        private bool Consume(string root, Folder folder, Queue<Folder> pending, LocalFileId identity)
        {
            // Both directory formats provide identity, size and timestamps.
            // File contents and individual file handles are never needed while indexing.
            var remaining = _page.AsSpan();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (++_entries > MaxEntries || _chars >= MaxPathChars) { _stop = _truncated = true; return false; }
                if (!TryEntry(remaining, identity.Legacy, out var entry, out var name))
                { _skipped++; return false; }
                if (name is not ("." or ".."))
                {
                    if (ExcludedAttributes(entry.Attributes) || name[0] == '.') _excluded++;
                    else if (name.ContainsAny(InvalidChars) || name[^1] is ' ' or '.' || entry.Id == Guid.Empty ||
                        folder.Path.Length + 1 + name.Length > 32767) _skipped++;
                    else
                    {
                        // Materialise the full path only. Most entries are files,
                        // and their leaf name is already in the native page.
                        string path = Path.Join(folder.Path.AsSpan(), name);
                        if (exclusions.Contains(path)) _excluded++;
                        else if (entry.Attributes.HasFlag(FileAttributes.Directory))
                        {
                            if (ExcludedDirectory(name.ToString())) _excluded++;
                            else if (folder.Depth >= MaxDepth || _seen.Count >= MaxDirectories) _truncated = true;
                            else if (_seen.Add(path))
                            {
                                _chars += path.Length;
                                pending.Enqueue(new(path, folder.Depth + 1, entry.Id));
                            }
                        }
                        else if (entry.Length < 0 || entry.Modified < 0 || entry.Modified > DateTime.MaxValue.ToFileTimeUtc())
                            _skipped++;
                        else if (_files.Count == limit) { _stop = _truncated = true; return false; }
                        else
                        {
                            _chars += path.Length;
                            _files.Add(new SearchFile(root, path, DateTime.FromFileTimeUtc(entry.Modified),
                                entry.Length) { Volume = identity.Volume, FileId = entry.Id });
                        }
                    }
                }
                if (entry.Next == 0) return true;
                remaining = remaining[entry.Next..];
            }
        }
    }

    internal static bool WithinBudget(int entries, int characters) =>
        entries < MaxEntries && characters < MaxPathChars;

    // A notification is a hint, never authority to open a path. Pin the
    // ancestors, verify against the original scope and reject directory
    // topology changes. The caller uses the normal bounded scan on failure.
    internal static bool TryRefresh(string path, SearchFolders scope, out SearchFile? file)
    {
        file = null;
        try
        {
            if (Normalise(path) != path || Path.GetFileName(path).StartsWith('.') ||
                Exclusions(scope.Excluded) is not { } exclusions || Blocked(path, exclusions)) return false;
            string? root = null;
            foreach (var possible in scope.Roots)
                if (Inside(path, possible) && (root == null || possible.Length > root.Length)) root = possible;
            if (root == null || !SafeRoot(root) || Path.GetDirectoryName(path) is not { } parent) return false;
            using var pins = new FileOperations.DirectoryPins();
            pins.Add(parent);
            int depth = 0;
            for (int slash = path.IndexOf('\\', root.Length + 1); slash >= 0; slash = path.IndexOf('\\', slash + 1))
            {
                string directory = path[..slash];
                if (++depth > MaxDepth || ExcludedDirectory(Path.GetFileName(directory)) ||
                    ExcludedAttributes(File.GetAttributes(directory))) return false;
            }
            try
            {
                var row = FileOperations.Pick(path);
                if (row.IsFolder) return false;
                file = new SearchFile(root, row.Path, row.ModifiedUtc, row.Size) { FileId = row.FileId, Volume = row.Volume };
                return true;
            }
            catch (IOException e) when (e.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 2 })
            {
                // ERROR_FILE_NOT_FOUND, with the parent still pinned.
                return true;
            }
        }
        catch (Exception e) when (Unavailable(e) || e is InvalidOperationException) { return false; }
    }

    internal static bool IsCurrent(SearchFile file, IReadOnlyList<string> roots, IReadOnlyList<string>? excluded = null) =>
        Check(file, roots, excluded, null, default, default);

    internal static bool ReadContent(SearchFile file, SearchFolders scope, Span<byte> destination, CancellationToken token) =>
        destination.Length == file.Size && scope.AllowsContent(file.FullPath) &&
        Check(file, scope.Roots, scope.Excluded, scope, destination, token);

    private static bool Check(SearchFile file, IReadOnlyList<string> roots, IReadOnlyList<string>? excluded,
        SearchFolders? content, Span<byte> destination, CancellationToken token)
    {
        try
        {
            if (file == null || file.FileId == Guid.Empty || file.Size < 0 ||
                Normalise(file.Root) is not { } root || root != file.Root ||
                Normalise(file.FullPath) is not { } path || path != file.FullPath || !Inside(path, root) ||
                Exclusions(excluded) is not { } exclusions || Blocked(path, exclusions)) return false;
            bool included = false;
            for (int i = 0; i < Math.Min(roots.Count, MaxRoots); i++)
                if (string.Equals(Normalise(roots[i]), root, StringComparison.OrdinalIgnoreCase)) { included = true; break; }
            if (!included || !SafeRoot(root)) return false;
            int depth = 0;
            for (int slash = path.IndexOf('\\', root.Length + 1); slash >= 0; slash = path.IndexOf('\\', slash + 1))
            {
                string directory = path[..slash];
                var attr = File.GetAttributes(directory);
                if (++depth > MaxDepth || !attr.HasFlag(FileAttributes.Directory) || ExcludedAttributes(attr) ||
                    ExcludedDirectory(Path.GetFileName(directory))) return false;
            }
            if (file.Name.StartsWith('.') || ExcludedAttributes(File.GetAttributes(path))) return false;
            var buffer = new char[path.Length + 5];
            bool Matches(SafeFileHandle source) =>
                Identify(source, path, buffer, out var identity, out var basic) &&
                identity.Volume == file.Volume && identity.Id == file.FileId && !basic.Attributes.HasFlag(FileAttributes.Directory) &&
                basic.Modified == file.Modified.ToFileTime() &&
                ReadStandard(source, 1, out var info, Marshal.SizeOf<StandardInfo>()) && info.Size == file.Size &&
                info.DeletePending == 0 && (content == null || info.Links == 1);
            using var handle = Open(path, directory: false);
            if (!Matches(handle)) return false;
            if (content == null) return true;

            // Upgrade the verified object, never reopen a name that can be replaced between checks.
            token.ThrowIfCancellationRequested();
            if (!content.AllowsContent(path)) return false;
            // OPEN_NO_RECALL is used on the initial metadata open. Windows rejects it on ReOpenFile.
            // Reopen only the already-checked local object and reject any attribute change before reading.
            const uint read = 0x80000000, openReparsePoint = 0x00200000;
            using var reader = ReOpenFile(handle, read, FileShare.Read, openReparsePoint);
            if (!Matches(reader)) return false;
            for (int offset = 0; offset < destination.Length;)
            {
                token.ThrowIfCancellationRequested();
                int length = Math.Min(32768, destination.Length - offset);
                int received = RandomAccess.Read(reader, destination.Slice(offset, length), offset);
                if (received == 0) return false;
                offset += received;
            }
            return Matches(reader) && content.AllowsContent(path);
        }
        catch (Exception e) when (Unavailable(e)) { return false; }
    }

    private static SafeFileHandle Open(string path, bool directory)
    {
        const uint attributes = 0x80, listDirectory = 1, backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000, noRecall = 0x00100000, openExisting = 3;
        return CreateFileW(@"\\?\" + path, attributes | (directory ? listDirectory : 0), FileShare.ReadWrite | FileShare.Delete,
            0, openExisting, backupSemantics | openReparsePoint | noRecall, 0);
    }

    // Windows marks the Public Desktop folder itself hidden. Only direct
    // browsing of that known folder ignores the bit. Its children are
    // filtered normally, and indexing never opts into these exceptions.
    internal static FileAttributes ListingIgnore(string expected, string publicDesktop) =>
        expected.Length == 3 ? FileAttributes.Hidden | FileAttributes.System :
        publicDesktop.Length > 3 && string.Equals(expected, publicDesktop, StringComparison.OrdinalIgnoreCase)
            ? FileAttributes.Hidden : 0;

    private static bool Identify(SafeFileHandle handle, string expected, char[] buffer, out LocalFileId identity, out BasicInfo info,
        bool listing = false, bool diskUsage = false, bool interactive = false)
    {
        identity = default;
        info = default;
        if (!LocalFileId.TryRead(handle, out identity, listing && expected.Length == 3) ||
            !ReadBasic(handle, 0, out info, Marshal.SizeOf<BasicInfo>())) return false;
        // The cloud exception belongs to direct navigation and deliberate
        // opening only. Never extend it to search, disk maps or transfers.
        var attributes = info.Attributes;
        if (interactive && (attributes & Remote) != 0)
        {
            if (attributes.HasFlag(FileAttributes.ReparsePoint) &&
                (!ReadTag(handle, 9, out var tag, 8) || !CloudTag((uint)(tag >> 32)))) return false;
            attributes &= ~Remote;
        }
        if (ExcludedAttributes(diskUsage ? attributes & ~(FileAttributes.Hidden | FileAttributes.System) : attributes))
        {
            if (!listing) return false;
            var ignore = ListingIgnore(expected, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolderOption.DoNotVerify));
            if (ExcludedAttributes(attributes & ~ignore)) return false;
        }
        // Detect substituted ancestors and short-name aliases before enumerating or returning a file.
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        return length > 4 && length < buffer.Length && buffer.AsSpan(0, 4).SequenceEqual(@"\\?\") &&
            MemoryExtensions.Equals(buffer.AsSpan(4, (int)length - 4), expected, StringComparison.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Explicit, Size = Header)]
    internal struct DirectoryEntry
    {
        internal const int Header = 88;
        [FieldOffset(0)] public int Next;
        [FieldOffset(8)] public long Created;
        [FieldOffset(24)] public long Modified;
        [FieldOffset(40)] public long Length;
        [FieldOffset(48)] public long Allocated;
        [FieldOffset(56)] public FileAttributes Attributes;
        [FieldOffset(60)] public int NameBytes;
        [FieldOffset(68)] public uint ReparseTag;
        [FieldOffset(72)] public Guid Id;
    }

    internal static bool TryEntry(ReadOnlySpan<byte> remaining, bool legacy, out DirectoryEntry entry,
        out ReadOnlySpan<char> name)
    {
        name = default;
        int header = legacy ? 104 : DirectoryEntry.Header;
        if (!MemoryMarshal.TryRead(remaining, out entry) ||
            entry.NameBytes is <= 0 or > 510 || (entry.NameBytes & 1) != 0 ||
            entry.NameBytes > remaining.Length - header ||
            (entry.Next != 0 && (entry.Next < header + entry.NameBytes || entry.Next > remaining.Length))) return false;
        if (legacy)
        {
            entry.ReparseTag = 0; // FILE_ID_BOTH_DIR_INFO carries a short name here.
            entry.Id = LocalFileId.FromIndex(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(remaining[96..]), entry.Created);
        }
        name = MemoryMarshal.Cast<byte, char>(remaining.Slice(header, entry.NameBytes));
        return true;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct BasicInfo
    {
        [FieldOffset(16)] public long Modified;
        [FieldOffset(32)] public FileAttributes Attributes;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct StandardInfo
    {
        [FieldOffset(8)] public long Size;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public byte DeletePending;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle ReOpenFile(SafeFileHandle source, uint access, FileShare share, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadStandard(SafeFileHandle handle, int kind, out StandardInfo value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] buffer, uint length, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadDirectory(SafeFileHandle handle, int kind, [Out] byte[] data, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadBasic(SafeFileHandle handle, int kind, out BasicInfo value, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadTag(SafeFileHandle handle, int kind, out ulong value, int size);
}
