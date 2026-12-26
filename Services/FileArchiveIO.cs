using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static partial class FileOperations
{
    // The caller pins the ancestors as well. This handle stays open throughout
    // compression or extraction, including when the system helper reads the file.
    internal static SafeFileHandle ArchiveSource(FileItem source)
    {
        _ = Parent(source);
        var handle = Open(source.Path, ReadData, FileShare.Read);
        try
        {
            // NTFS can return an old directory timestamp in its parent's index.
            // We walk contents afresh while holding this exact folder open.
            if (source.IsFolder && ReadBasic(handle, 0, out var actual, Marshal.SizeOf<Basic>()))
                source = source with { ModifiedUtc = DateTime.FromFileTimeUtc(actual.Modified) };
            Verify(handle, source);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    // Remove only an object that this operation created, by verified handle.
    // No recursive or path-only deletion. A nonempty directory is left intact.
    internal static void DiscardArchiveTemp(FileItem created)
    {
        using var pins = new DirectoryPins();
        pins.Add(Parent(created));
        using var handle = Open(created.Path, RenameAccess, FileShare.Read);
        Check(handle, created.Path, created.IsFolder);
        if (!ReadIdentity(handle, 18, out var id, Marshal.SizeOf<Identity>()) ||
            id.Id != created.FileId || id.Volume != created.Volume ||
            !SetFileInformationByHandle(handle, 4, [1, 0, 0, 0], 4)) throw Failure();
    }
}

internal static partial class FileArchive
{
    // Build beside the destination, then publish with one no-replace rename.
    // Track every created item so that cancellation can't delete a pre-existing file.
    private sealed class Staging(string directory, string name) : IDisposable
    {
        private readonly List<FileItem> _made = [];
        private readonly Dictionary<string, string> _folders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly string Temp = Path.Join(directory, ".daybreak-" + Guid.NewGuid().ToString("N"));

        internal void StartFolder()
        {
            FileOperations.CreateFolder(directory, Path.GetFileName(Temp));
            _made.Add(FileOperations.Pick(Temp));
            _folders.Add("", Temp);
        }

        internal string EnsureFolder(string relative)
        {
            if (_folders.TryGetValue(relative, out string? path)) return path;
            if (_made.Count > MaxEntries) throw Limit();
            string parent = EnsureFolder(Path.GetDirectoryName(relative) ?? "");
            path = FileOperations.CreateFolder(parent, Path.GetFileName(relative));
            _made.Add(FileOperations.Pick(path));
            _folders.Add(relative, path);
            return path;
        }

        internal FileStream NewFile(string path)
        {
            if (_made.Count > MaxEntries) throw Limit();
            var file = new FileStream(FileOperations.Native(path), FileMode.CreateNew, FileAccess.Write,
                FileShare.Read, Chunk, FileOptions.SequentialScan);
            try { _made.Add(FileOperations.Pick(path)); return file; }
            catch { file.Dispose(); throw; }
        }

        internal FileItem Commit(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var item = FileOperations.Pick(Temp);
            if (item.FileId != _made[0].FileId || item.Volume != _made[0].Volume)
                throw new IOException("The temporary archive output changed.");
            string path = FileOperations.Rename(item, name);
            _made.Clear();
            return item with { Path = path, Name = name };
        }

        public void Dispose()
        {
            for (int i = _made.Count - 1; i >= 0; i--)
            {
                try { FileOperations.DiscardArchiveTemp(_made[i]); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    // A changed identity, unexpected child or busy file is never
                    // grounds to fall back to a recursive delete.
                }
            }
        }
    }

    // Never downgrade downloaded content by dropping its attachment mark.
    // Read only the bounded ADS and never display or log its contents.
    private static byte[]? ReadZone(string source)
    {
        try
        {
            using var stream = new FileStream(FileOperations.Native(source) + ":Zone.Identifier",
                FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 1 or > 65536) throw new IOException("Invalid download zone metadata.");
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            return data;
        }
        catch (FileNotFoundException) { return null; }
        catch (IOException e) when ((e.HResult & 0xffff) is 50 or 123 &&
            new DriveInfo(source[..3]).DriveFormat is "FAT" or "FAT32" or "exFAT")
        { return null; } // A source volume without named streams cannot carry this mark.
    }

    private static void Mark(string destination, byte[]? zone)
    {
        if (zone == null) return;
        using var stream = new FileStream(FileOperations.Native(destination) + ":Zone.Identifier",
            FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(zone);
    }
}
