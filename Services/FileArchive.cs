using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static partial class FileArchive
{
    private const int MaxEntries = 10_000, MaxDepth = 32, Chunk = 65536;
    private const long MaxInput = 2L << 30, MaxData = 1L << 30;
    private static InvalidDataException Limit() =>
        new("Archive limit reached. Use up to 10,000 items, 32 levels and 1 GiB of unpacked data.");

    internal static bool RequiresHelper(FileItem item) =>
        Path.GetExtension(item.Name).ToLowerInvariant() is ".7z" or ".rar";

    internal static bool CanExtract(FileItem item) => !item.IsFolder && !item.OnShare &&
        (RequiresHelper(item) || item.Name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
         Path.GetExtension(item.Name).ToLowerInvariant() is ".zip" or ".tar" or ".tgz");

    internal static string FolderName(FileItem item)
    {
        var name = item.Name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
            ? item.Name[..^7] : Path.GetFileNameWithoutExtension(item.Name);
        return string.IsNullOrWhiteSpace(name) ? "Extracted files" : name;
    }

    private static string ValidateDestination(string directory, string name)
    {
        string path = FileOperations.Child(directory, name);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Choose a name that doesn’t already exist.");
        return path;
    }

    internal static FileItem Create(IReadOnlyList<FileItem> items, string directory, string name,
        CancellationToken token, IProgress<string>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        if (items.Count is 0 or > MaxEntries) throw Limit();
        directory = FileBrowser.Normalize(directory);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Enter a ZIP name.");
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name += ".zip";
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(directory);
        string output = ValidateDestination(directory, name);
        if (items.Any(i => i.IsFolder && output.StartsWith(i.Path + "\\", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose a destination outside the folders being compressed.");

        var catalog = new Catalog(progress, token);
        using var stage = new Staging(directory, name);
        using (var file = stage.NewFile(stage.Temp))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
        {
            int zone = 0;
            void Write(FileItem item, string relative)
            {
                token.ThrowIfCancellationRequested();
                using var input = FileOperations.ArchiveSource(item);
                relative = catalog.Add(relative, item.IsFolder, item.Size);
                var entry = archive.CreateEntry(relative.Replace('\\', '/') + (item.IsFolder ? "/" : ""));
                if (item.ModifiedUtc.Year is >= 1981 and <= 2106)
                    entry.LastWriteTime = new DateTimeOffset(item.ModifiedUtc).ToLocalTime();
                if (item.IsFolder)
                {
                    var children = FileBrowser.ReadBounded(item.Path, token, MaxEntries);
                    if (children.Truncated) throw Limit();
                    if (children.Skipped != 0)
                        throw new IOException("A folder contains hidden, linked or unavailable items. No partial ZIP was saved.");
                    foreach (var child in children.Items) Write(child, Path.Join(relative, child.Name));
                    return;
                }
                if (zone < 4 && ReadZone(item.Path) is { } origin)
                {
                    // Preserve download restrictions without embedding original URLs.
                    zone = Encoding.UTF8.GetString(origin).ReplaceLineEndings("\n").Split('\n')
                        .Any(line => line.Trim().Equals("ZoneId=3", StringComparison.OrdinalIgnoreCase)) ? 3 : 4;
                }
                using var source = new FileStream(input, FileAccess.Read);
                using var destination = entry.Open();
                catalog.Transfer(source, destination, item.Size, null);
            }

            foreach (var item in items)
            {
                using var parent = new FileOperations.DirectoryPins();
                parent.Add(Path.GetDirectoryName(FileBrowser.Normalize(item.Path)) ??
                    throw new ArgumentException("Choose an item inside a local folder."));
                Write(item, item.Name);
            }
            if (zone > 0) Mark(stage.Temp, Encoding.ASCII.GetBytes($"[ZoneTransfer]\r\nZoneId={zone}\r\n"));
        }
        return stage.Commit(token);
    }

    internal static FileItem Extract(FileItem item, string directory, string name, CancellationToken token,
        IProgress<string>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        directory = FileBrowser.Normalize(directory);
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(directory);
        ValidateDestination(directory, name);
        using var stage = new Staging(directory, name);
        stage.StartFolder();
        using (var guard = new FileOperations.DirectoryPins())
        {
            guard.Add(stage.Temp);
            Read(item, stage, progress, token);
        }
        return stage.Commit(token);
    }

    internal static string Preview(FileItem item, CancellationToken token) => Read(item, null, null, token);

    private static string Read(FileItem item, Staging? stage, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanExtract(item)) throw new InvalidDataException("Choose a supported local archive.");
        if (item.Size is < 1 or > MaxInput) throw new InvalidDataException("Choose an archive no larger than 2 GiB.");
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(Path.GetDirectoryName(FileBrowser.Normalize(item.Path))!);
        using var input = new FileStream(FileOperations.ArchiveSource(item), FileAccess.Read);
        var zone = stage == null ? null : ReadZone(item.Path);
        var catalog = new Catalog(progress, token);

        void Visit(string raw, bool folder, long size, Stream? stream, DateTimeOffset time, uint? checksum)
        {
            string path = catalog.Add(raw, folder, size);
            if (stage == null)
            {
                // Streaming TAR readers advance through each entry, even in preview mode.
                if (stream != null) catalog.Transfer(stream, Stream.Null, size, null);
                return;
            }
            if (folder) { stage.EnsureFolder(path); return; }
            string parent = stage.EnsureFolder(Path.GetDirectoryName(path) ?? "");
            using var guard = new FileOperations.DirectoryPins();
            guard.Add(parent);
            string target = FileOperations.Child(parent, Path.GetFileName(path));
            using var output = stage.NewFile(target);
            Mark(target, zone);
            catalog.Transfer(stream, output, size, checksum);
            output.Flush();
            if (time.Year >= 1602) File.SetLastWriteTimeUtc(output.SafeFileHandle, time.UtcDateTime);
        }

        void ReadTar(Stream stream)
        {
            using var bounded = new TarInput(stream, token);
            using var tar = new TarReader(bounded, leaveOpen: true);
            while (tar.GetNextEntry(copyData: false) is { } entry)
            {
                token.ThrowIfCancellationRequested();
                if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
                if (bounded.DeclaredSize != entry.Length) throw new InvalidDataException("Inconsistent TAR size.");
                if (entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    throw new InvalidDataException("Archive links and special items are unsupported.");
                if (entry.EntryType == TarEntryType.Directory && entry.Name is "." or "./") continue;
                Visit(entry.Name, entry.EntryType == TarEntryType.Directory, entry.Length, entry.DataStream,
                    entry.ModificationTime, null);
            }
            bounded.Finish();
        }

        string ext = Path.GetExtension(item.Name).ToLowerInvariant();
        if (ext == ".zip")
        {
            CheckZipDirectory(input);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                int unix = (entry.ExternalAttributes >> 16) & 0xf000;
                if (unix is not (0 or 0x4000 or 0x8000) ||
                    (entry.ExternalAttributes & (int)(FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    throw new InvalidDataException("Archive links and special items are unsupported.");
                if (entry.IsEncrypted) throw new InvalidDataException("Encrypted ZIP entries are unsupported.");
                bool folder = unix == 0x4000 || (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0 ||
                    entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                using var stream = stage == null || folder ? null : entry.Open();
                Visit(entry.FullName, folder, entry.Length, stream, entry.LastWriteTime, entry.Crc32);
            }
        }
        else if (ext == ".tar") ReadTar(input);
        else if (RequiresHelper(item)) ConvertToTar(item, input, ReadTar, token);
        else
        {
            using var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen: true);
            ReadTar(gzip);
        }
        token.ThrowIfCancellationRequested();
        return catalog.Summary;
    }

    // Reject unbounded central directories before ZipArchive materialises its index.
    private static void CheckZipDirectory(FileStream stream)
    {
        int length = (int)Math.Min(stream.Length, 65535 + 22);
        var tail = new byte[length];
        stream.Position = stream.Length - length;
        stream.ReadExactly(tail);
        stream.Position = 0;
        for (int i = length - 22; i >= 0; i--)
        {
            var end = tail.AsSpan(i);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50 ||
                BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length - 22) continue;
            if (BinaryPrimitives.ReadUInt16LittleEndian(end[10..]) > MaxEntries ||
                BinaryPrimitives.ReadUInt32LittleEndian(end[12..]) > 16 * 1024 * 1024) throw Limit();
            return;
        }
        throw new InvalidDataException("The ZIP directory is incomplete.");
    }

    private sealed class Catalog(IProgress<string>? progress, CancellationToken token)
    {
        private readonly HashSet<string> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly StringBuilder _preview = new();
        private readonly byte[] _buffer = new byte[Chunk];
        private long _total, _characters;

        internal string Summary => $"{_entries.Count:N0} items · {_total:N0} bytes unpacked\n\n" + _preview;

        internal string Add(string name, bool directory, long bytes)
        {
            token.ThrowIfCancellationRequested();
            if (bytes < 0 || bytes > MaxData - _total || _entries.Count >= MaxEntries ||
                name.Length > 2048 || (_characters += name.Length) > 4 * 1024 * 1024) throw Limit();
            if (directory && bytes != 0) throw new InvalidDataException("A folder entry contains unexpected data.");
            string path = name.Replace('/', '\\');
            if (directory && path.EndsWith('\\')) path = path[..^1];
            while (path.StartsWith(".\\", StringComparison.Ordinal)) path = path[2..];
            if (path.Length == 0 || path.EndsWith('\\') || path.Count(c => c == '\\') >= MaxDepth ||
                path.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
                !WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, @"C:\" + path, null, out _, out _))
                throw new InvalidDataException("The archive contains an unsafe or unsupported path.");
            if (!_entries.Add(path)) throw new InvalidDataException("The archive contains duplicate Windows names.");
            _total += bytes;
            if (_entries.Count <= 150) _preview.AppendLine(path + (directory ? "\\" : ""));
            else if (_entries.Count == 151) _preview.AppendLine("…");
            if (_entries.Count == 1 || _entries.Count % 25 == 0)
                progress?.Report($"{_entries.Count:N0} items · {_total:N0} bytes");
            return path;
        }

        internal void Transfer(Stream? source, Stream target, long size, uint? expectedCrc)
        {
            long written = 0;
            uint checksum = uint.MaxValue;
            while (source != null)
            {
                token.ThrowIfCancellationRequested();
                int length = source.Read(_buffer);
                if (length == 0) break;
                if (length > size - written) throw new InvalidDataException("Archive data exceeds the declared size.");
                if (expectedCrc != null)
                    for (int i = 0; i < length; i++) checksum = (checksum >> 8) ^ CrcTable[(_buffer[i] ^ checksum) & 255];
                target.Write(_buffer, 0, length);
                written += length;
            }
            if (size != written || (expectedCrc != null && ~checksum != expectedCrc))
                throw new InvalidDataException("A file failed its archive integrity check.");
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index;
        for (int i = 0; i < 8; i++) value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
        return value;
    }).ToArray();
}
