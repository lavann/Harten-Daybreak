using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal sealed record FileItem(string Path, string Name, bool IsFolder, long Size, DateTime ModifiedUtc)
{
    internal ulong Volume { get; init; }
    internal Guid FileId { get; init; }
    internal bool LegacyId { get; init; }
    internal bool Hidden {get;init;}
    internal bool Cloud {get;init;}
    internal bool OnlineOnly {get;init;}
    internal bool ViewOnly=>Hidden || Cloud || OnlineOnly;
    public string Indicator=>OnlineOnly?"Online only":Cloud?"Cloud":Hidden?"Hidden":"";
    public string Caption=>Indicator==""?Name:Name+" · "+Indicator;
    internal bool OnShare => FileShares.IsShare(Path);

    public string Type => IsFolder ? "Folder" : System.IO.Path.GetExtension(Name) is { Length: > 1 } extension
        ? extension[1..].ToUpperInvariant() + " file" : "File";

    public string SizeLabel => IsFolder ? "" : FormatLength(Size);
    internal static string FormatLength(long size) => size switch
    {
        < 1024 => $"{size:N0} B",
        < 1024 * 1024 => $"{size / 1024d:0.#} KB",
        < 1024 * 1024 * 1024 => $"{size / 1048576d:0.#} MB",
        < 1L << 40 => $"{size / 1073741824d:0.#} GB",
        _ => $"{size / (double)(1L << 40):0.#} TB"
    };

    public string ModifiedLabel => ModifiedUtc==default?"":ModifiedUtc.ToLocalTime().ToString("g");
}

internal sealed record FolderListing(string Path, FileItem[] Items, bool Truncated, int Skipped)
{
    internal bool LegacyIds { get; init; }
}

internal static class FileBrowser
{
    internal const int Limit = 50_000;
    internal static bool Local(DriveType type) =>
        type is DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom;

    // Syntactic only. Navigation never probes a child until its drive and
    // ancestors have been checked on the background listing thread.
    internal static string Normalize(string path) =>
        WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, path, null, out var target, out _)
            ? target!.Value : throw new ArgumentException("Enter an absolute local path such as C:\\Projects.");

    // Route only to folder navigation and selection. Never execute the supplied item.
    internal static (string Folder,string? Selection) Handoff(string option,string path)
    {
        if(option is not ("--select" or "--files"))throw new ArgumentException("Expected --files or --select.");
        var item=FileShares.Normalize(path);
        if(option=="--files")return (item,null);
        var parent=FileShares.Parent(item);
        if(parent==null || FileShares.IsServer(parent))throw new ArgumentException("Select a file or folder below a drive or share root.");
        return (parent,item);
    }
    internal static string? Parent(string folder) => FileShares.Parent(folder);

    internal static bool IsCurrent(FileItem item) => CheckCurrent(item, default, default);

    internal static bool CheckCurrent(FileItem item, Span<byte> destination, CancellationToken token) =>
        item.OnShare ? FileShares.CheckCurrent(item, destination, token) : FileOperations.CheckCurrent(item, destination, token);

    // Only direct Files navigation opts into network locations. Resolve
    // mapped letters once, so following a saved row cannot follow a remap.
    internal static FolderListing Browse(string path, CancellationToken token,bool? showHidden=null)
    {
        token.ThrowIfCancellationRequested();
        string folder = FileShares.ForNavigation(path);
        if(FileShares.IsServer(folder))return FileShares.ListServer(folder,token);
        if(FileShares.IsShare(folder))return FileShares.List(folder,token,showHidden:showHidden==true);
        return showHidden.HasValue ? ReadBounded(folder,token,Limit,includeHidden:showHidden.Value,interactive:true) : Read(folder,token);
    }

    internal static string? Preview(FileItem item, CancellationToken token) => FileText.Preview(item, token);

    internal static FolderListing Read(string path, CancellationToken token) => ReadBounded(path, token, Limit);

    internal static FolderListing ReadBounded(string path, CancellationToken token, int limit,
        Action<FileItem>? visit=null,bool includeHidden=false,bool interactive=false)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Files);
        token.ThrowIfCancellationRequested();
        string folder = Normalize(path);
        if (!Local(new DriveInfo(folder[..3]).DriveType))
            throw new IOException("Choose an available local drive.");
        return FileInventory.ListFolder(folder, token, Math.Clamp(limit, 1, Limit),visit,includeHidden,interactive);
    }

    internal static FileItem[] Filter(FileItem[] items, string query, string order, bool descending, CancellationToken token,
        IReadOnlyDictionary<FileItem,FolderSize>? folderSizes=null)
    {
        token.ThrowIfCancellationRequested();
        string term = query.Trim();
        bool Include(FileItem item)
        {
            token.ThrowIfCancellationRequested();
            return term.Length == 0 || item.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                FileMatcher.NameScore(item.Name, term) > 0;
        }

        // Group folders first in both directions and use stable name ties.
        // LINQ computes the selected key once per row, including type labels.
        var groups = items.Where(Include).OrderByDescending(item => item.IsFolder);
        long Length(FileItem item) => item.IsFolder && folderSizes!=null
            ? folderSizes.GetValueOrDefault(item).Bytes ?? (descending ? long.MinValue : long.MaxValue)
            : item.Size;
        var byName = StringComparer.OrdinalIgnoreCase;
        var sorted = order switch
        {
            "Modified" => descending ? groups.ThenByDescending(i => i.ModifiedUtc) : groups.ThenBy(i => i.ModifiedUtc),
            "Size" => descending ? groups.ThenByDescending(Length) : groups.ThenBy(Length),
            "Type" => descending ? groups.ThenByDescending(i => i.Type, byName) : groups.ThenBy(i => i.Type, byName),
            _ => descending ? groups.ThenByDescending(i => i.Name, byName) : groups.ThenBy(i => i.Name, byName)
        };
        var result = sorted.ThenBy(i => i.Name, byName).ThenBy(i => i.Name, StringComparer.Ordinal).ToArray();
        token.ThrowIfCancellationRequested();
        return result;
    }
}

internal sealed class FolderHistory
{
    private readonly List<string> _paths = [];
    private int _at = -1;
    internal string? Current => _at >= 0 ? _paths[_at] : null;
    internal string? Back => _at > 0 ? _paths[_at - 1] : null;
    internal string? Forward => _at + 1 < _paths.Count ? _paths[_at + 1] : null;

    internal void Visit(string path)
    {
        string next = FileShares.Address(path);
        if (string.Equals(Current, next, StringComparison.OrdinalIgnoreCase)) return;
        _paths.RemoveRange(_at + 1, _paths.Count - _at - 1);
        if (_paths.Count == 100) _paths.RemoveAt(0);
        _paths.Add(next);
        _at = _paths.Count - 1;
    }

    internal void Previous() { if (Back != null) _at--; }
    internal void Next() { if (Forward != null) _at++; }

    internal void Relocate(string original, string destination)
    {
        for (int i = 0; i < _paths.Count; i++)
            if (_paths[i].Equals(original, StringComparison.OrdinalIgnoreCase) ||
                _paths[i].StartsWith(original + "\\", StringComparison.OrdinalIgnoreCase))
                _paths[i] = destination + _paths[i][original.Length..];
    }
}

internal static partial class FileInventory
{
    // Cloud Files tags use bits 12–15 for provider variants. Never apply
    // this exception to a junction, symbolic link, index or transfer.
    internal static bool CloudTag(uint tag)=>(tag & ~0xF000u)==0x9000001Au;
    private const FileAttributes Recall=FileAttributes.Offline|(FileAttributes)0x40000|(FileAttributes)0x400000;

    internal static bool VisibleInFiles(FileAttributes flags,uint tag,bool hidden)
    {
        if((flags&FileAttributes.Device)!=0)return false;
        if((flags & FileAttributes.ReparsePoint)!=0 && !CloudTag(tag))return false;
        return hidden || (flags&(FileAttributes.System|FileAttributes.Hidden))==0;
    }

    // Metadata only until a local thumbnail is explicitly requested. Opening
    // an online document is left to its default handler after a double-click.
    internal static bool CheckVisibleFile(FileItem item, Span<byte> bytes, CancellationToken token)
    {
        if (!item.ViewOnly || item.IsFolder || item.OnShare || item.FileId == Guid.Empty ||
            (!bytes.IsEmpty && (item.OnlineOnly || item.Size != bytes.Length))) return false;
        try
        {
            string path = FileBrowser.Normalize(item.Path);
            if (!FileBrowser.Local(new DriveInfo(path[..3]).DriveType)) return false;
            CheckParents(path, true, token);
            bool read = !bytes.IsEmpty;
            var buffer = new char[path.Length + 5];
            bool Matches(Microsoft.Win32.SafeHandles.SafeFileHandle h) =>
                Identify(h, path, buffer, out var id, out var basic, diskUsage: item.Hidden, interactive:true) &&
                (!read || (basic.Attributes & Recall) == 0) && !basic.Attributes.HasFlag(FileAttributes.Directory) &&
                id.Id == item.FileId && id.Legacy == item.LegacyId && id.Volume == item.Volume &&
                basic.Modified == item.ModifiedUtc.ToFileTimeUtc() &&
                ReadStandard(h, 1, out var info, Marshal.SizeOf<StandardInfo>()) &&
                info.Size == item.Size && info.DeletePending == 0 && info.Links == 1;
            using var source = Open(path, directory:false);
            if (!Matches(source)) return false;
            if (!read) return true;
            token.ThrowIfCancellationRequested();
            using var reader = ReOpenFile(source, 0x80000000, FileShare.Read, 0x00200000);
            if (!Matches(reader)) return false;
            for (int offset=0; offset<bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                int n = RandomAccess.Read(reader, bytes.Slice(offset, Math.Min(32768, bytes.Length-offset)), offset);
                if (n == 0) return false;
                offset += n;
            }
            return Matches(reader);
        }
        catch (Exception e) when (Unavailable(e)) { return false; }
    }

    private static void CheckParents(string folder, bool interactive, CancellationToken token)
    {
        for (int end=3; end<folder.Length;)
        {
            token.ThrowIfCancellationRequested();
            var part = folder[..end];
            var flags = File.GetAttributes(part);
            if ((flags & (Remote | FileAttributes.Directory)) != FileAttributes.Directory)
            {
                if (!interactive || !flags.HasFlag(FileAttributes.Directory))
                    throw new IOException("This folder is inside a link or an unavailable location.");
                using var pin = Open(part, directory:false);
                if (!Identify(pin, part, new char[part.Length+5], out _, out var basic, diskUsage:true, interactive:true)
                    || !basic.Attributes.HasFlag(FileAttributes.Directory))
                    throw new IOException("This folder is inside a link or an unavailable location.");
            }
            end = folder.IndexOf('\\', end + 1);
            if (end < 0) break;
        }
    }

    // Reuse the search inventory's pinned handle and native metadata format.
    // Browsing lists exactly one folder and includes ordinary project folders
    // such as bin, obj and dot names that the recursive index omits.
    internal static FolderListing ListFolder(string folder, CancellationToken token, int limit,
        Action<FileItem>? visit=null,bool includeHidden=false,bool interactive=false,bool permanent=false)
    {
        if(interactive && visit!=null || includeHidden && !interactive && visit==null)
            throw new InvalidOperationException("Invalid folder listing mode.");
        CheckParents(folder, interactive, token);

        using var handle = Open(folder, directory: true);
        if (!Identify(handle, folder, new char[folder.Length + 5], out var volume, out var info,
                listing:true,diskUsage:includeHidden,interactive:interactive) || !info.Attributes.HasFlag(FileAttributes.Directory) ||
            (includeHidden && !interactive && !permanent && info.Attributes.HasFlag(FileAttributes.System)))
            throw new IOException("This folder is unavailable. Choose an accessible local folder with file ID support.");

        var items = new List<FileItem>();
        var page = new byte[32 * 1024];
        int skipped = 0, examined = 0, chars = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!ReadDirectory(handle, volume.DirectoryClass, page, page.Length))
            {
                if (Marshal.GetLastPInvokeError() != 18) throw new IOException("Windows couldn’t finish listing this folder.");
                return new(folder, items.ToArray(), false, skipped) { LegacyIds = volume.Legacy };
            }
            var remaining = page.AsSpan();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!TryEntry(remaining, volume.Legacy, out var entry, out var name))
                    throw new IOException("Windows returned an incomplete folder listing.");
                if (name is not ("." or ".."))
                {
                    if (visit==null && ++examined > MaxEntries) return new(folder, items.ToArray(), true, skipped) { LegacyIds = volume.Legacy };
                    bool excluded=permanent ? ExcludedAttributes(entry.Attributes & ~(FileAttributes.Hidden|FileAttributes.System)) :
                        interactive?!VisibleInFiles(entry.Attributes,entry.ReparseTag,includeHidden):
                        ExcludedAttributes(includeHidden?entry.Attributes & ~FileAttributes.Hidden:entry.Attributes);
                    if (excluded || entry.Id == Guid.Empty || entry.Length < 0 ||
                        entry.Modified < 0 || entry.Modified > DateTime.MaxValue.ToFileTimeUtc() ||
                        folder.Length + 1 + name.Length > 32767 ||
                        !WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, @"C:\" + name.ToString(), null, out _, out _))
                        skipped++;
                    else
                    {
                        if (visit==null && (items.Count == limit || (chars += folder.Length + 1 + name.Length) > MaxPathChars))
                            return new(folder, items.ToArray(), true, skipped) { LegacyIds = volume.Legacy };
                        bool directory = entry.Attributes.HasFlag(FileAttributes.Directory);
                        string leaf = name.ToString();
                        var item=new FileItem(Path.Join(folder, leaf), leaf, directory,
                            directory ? 0 : entry.Length, DateTime.FromFileTimeUtc(entry.Modified))
                            { Volume = volume.Volume, FileId = entry.Id, LegacyId = volume.Legacy,
                              Hidden = interactive && (entry.Attributes&(FileAttributes.Hidden|FileAttributes.System))!=0,
                              Cloud = interactive && (CloudTag(entry.ReparseTag) || (entry.Attributes&Remote)!=0),
                              OnlineOnly = interactive && (entry.Attributes&Recall)!=0 };
                        if(visit==null)items.Add(item);
                        else visit(item);
                    }
                }
                if (entry.Next == 0) break;
                remaining = remaining[entry.Next..];
            }
        }
    }
}
