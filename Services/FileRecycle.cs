using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Daybreak;

internal sealed record RecycledItem(string Path, DateTime DeletedUtc, FileItem Stored)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool IsFolder => Stored.IsFolder;
    public long Size => Stored.Size;
    public string BinPath => Stored.Path;
    public string DeletedLabel => DeletedUtc.ToLocalTime().ToString("g");
    public string SizeLabel => Stored.SizeLabel;
}

internal static partial class FileRecycle
{
    internal static void CheckDrive(string path)
    {
        if (FileBrowser.Normalize(path) != path || path.Length <= 3 ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed ||
            path[3..].Split('\\').Any(p => p.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Only items outside the Recycle Bin on a fixed local drive can be recycled.");
    }

    private static string Bin(string drive)
    {
        using var user = WindowsIdentity.GetCurrent();
        return System.IO.Path.Join(drive[..3], "$Recycle.Bin",
            user.User?.Value ?? throw new IOException("Windows could not identify the signed-in account."));
    }

    // Read only the current user's local $I metadata. Windows alone creates
    // and moves bin entries. No unverified display name becomes a destination.
    internal static (string Path, DateTime At) Metadata(ReadOnlySpan<byte> bytes)
    {
        const string bad = "Windows could not verify the original location.";
        if (bytes.Length < 28 || bytes.Length > 65600) throw new IOException(bad);
        long format = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        long deleted = BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]);
        int offset = format == 1 ? 24 : 28;
        int count = format switch
        {
            1 => 260,
            2 => BinaryPrimitives.ReadInt32LittleEndian(bytes[24..]),
            _ => 0
        };
        if (deleted <= 0 || count is <= 1 or > 32768 || bytes.Length < offset + 2 * count)
            throw new IOException(bad);
        string raw = new UnicodeEncoding(false, false, true).GetString(bytes.Slice(offset, 2 * count));
        string path = raw.TrimEnd('\0');
        if (path.Length == raw.Length || path.Length <= 3 || path != FileBrowser.Normalize(path))
            throw new IOException(bad);
        return (path, DateTime.FromFileTimeUtc(deleted));
    }

    private static RecycledItem Inspect(string binPath)
    {
        string? directory = Path.GetDirectoryName(binPath);
        string name = Path.GetFileName(binPath);
        if (FileBrowser.Normalize(binPath) != binPath || directory == null ||
            !directory.Equals(Bin(binPath), StringComparison.OrdinalIgnoreCase) ||
            name.Length < 3 || !name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The Recycle Bin item is unavailable.");
        string info = Path.Join(directory, "$I" + name[2..]);
        var meta = FileOperations.Pick(info);
        if (meta.IsFolder || meta.Size is < 28 or > 65600) throw new IOException("Unknown Recycle Bin format.");
        var buffer = new byte[(int)meta.Size];
        if (!FileOperations.CheckCurrent(meta, buffer, default)) throw new IOException("The Recycle Bin item changed.");
        var (path, at) = Metadata(buffer);
        if (path[0] != binPath[0]) throw new IOException("The original drive is unavailable.");
        CheckDrive(path);
        return new(path, at, FileOperations.Pick(binPath));
    }

    private static bool Unavailable(Exception e) => e is ArgumentException or IOException or InvalidOperationException or
        NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException;

    internal static RecycledItem[] List(CancellationToken token = default)
    {
        var items = new List<RecycledItem>();
        int examined = 0;
        foreach (var drive in DriveInfo.GetDrives())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (drive.DriveType != DriveType.Fixed || LocalFileId.FatVolume(drive.DriveFormat)) continue;
                string folder = Bin(drive.Name);
                using var pins = new FileOperations.DirectoryPins();
                pins.Add(folder);
                foreach (string path in Directory.EnumerateFiles(folder, "$I*", SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    if (++examined > 50_000) break;
                    string name = Path.GetFileName(path);
                    try { items.Add(Inspect(Path.Join(folder, "$R" + name[2..]))); }
                    catch (Exception e) when (Unavailable(e)) { }
                }
            }
            catch (Exception e) when (Unavailable(e)) { }
        }
        return items.OrderByDescending(row => row.DeletedUtc).ToArray();
    }

    internal static void Verify(RecycledItem row)
    {
        if (Inspect(row.BinPath) != row) throw new IOException("The Recycle Bin item changed. Refresh before restoring.");
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(Path.GetDirectoryName(row.Path)!);
        FileBatch.Empty(row.Path);
    }

    internal static RecycledItem Send(FileItem source, CancellationToken token)
    {
        if (source.LegacyId)
            throw new IOException("Daybreak cannot verify Recycle Bin recovery on a FAT or exFAT drive.");
        CheckDrive(source.Path);
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(Path.GetDirectoryName(source.Path)!);
        if (!FileBrowser.IsCurrent(source)) throw new IOException("An item changed before recycling. Refresh and try again.");
        token.ThrowIfCancellationRequested();
        string? bin = Perform(source, null, token);
        static bool Matches(RecycledItem item, FileItem source) => item.Stored.FileId == source.FileId &&
            item.Stored.Volume == source.Volume && item.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(bin))
        {
            try
            {
                var row = Inspect(bin);
                if (Matches(row, source)) return row;
            }
            catch (Exception e) when (Unavailable(e)) { }
        }
        // Some shell providers omit the created item from the callback.
        // Match the original file ID as well as the path, never the name alone.
        return List().FirstOrDefault(row => Matches(row, source)) ??
            throw new IOException("Daybreak couldn’t verify the recycled item. Check the Windows Recycle Bin.");
    }

    internal static FileItem Restore(RecycledItem row)
    {
        if (row.Stored.LegacyId) throw new IOException("Use Windows to restore this FAT or exFAT item.");
        Verify(row);
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(Path.GetDirectoryName(row.Path)!);
        Perform(row.Stored, row, default);
        var restored = FileOperations.Pick(row.Path);
        if (restored.FileId != row.Stored.FileId || restored.Volume != row.Stored.Volume)
            throw new IOException("Windows could not verify the restored item.");
        return restored;
    }
}
