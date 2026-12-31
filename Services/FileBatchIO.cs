using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Daybreak;

internal sealed partial class FileBatch
{
    internal static FileItem Pick(string path) => FileShares.IsShare(path)
        ? FileShares.Pick(path) : FileOperations.Pick(path);
}

internal static partial class FileOperations
{
    // Capture the exact chosen object under the same path and attribute rules
    // used for actual operations. Never follow a link sent by a drag source.
    internal static FileItem Pick(string path)
        => PickForTransfer(path,false);

    internal static FileItem PickForTransfer(string path,bool includeHidden)
    {
        string full = FileBrowser.Normalize(path);
        if (full.Length <= 3) throw new ArgumentException("Choose an item inside a folder.");
        using var pins = new DirectoryPins();
        pins.Add(Path.GetDirectoryName(full)!);
        using var handle = Open(full, 0, FileShare.ReadWrite | FileShare.Delete);
        if (!ReadBasic(handle, 0, out var info, Marshal.SizeOf<Basic>())) throw Failure();
        bool folder = info.Attributes.HasFlag(FileAttributes.Directory);
        Check(handle, full, folder);
        if (FileInventory.ExcludedAttributes(includeHidden?info.Attributes & ~FileAttributes.Hidden:info.Attributes) ||
            !LocalFileId.TryRead(handle, out var id) ||
            !ReadStandard(handle, 1, out var data, Marshal.SizeOf<Standard>()) ||
            data.DeletePending != 0 || (!folder && (data.Links != 1 || data.Size < 0)))
            throw new InvalidOperationException(Changed);
        return new FileItem(full, Path.GetFileName(full), folder, folder ? 0 : data.Size,
            DateTime.FromFileTimeUtc(info.Modified)) { FileId = id.Id, Volume = id.Volume, LegacyId = id.Legacy };
    }
}
