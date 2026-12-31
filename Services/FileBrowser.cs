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

    internal static string? Parent(string folder) => FileShares.Parent(folder);

    internal static bool IsCurrent(FileItem item) => CheckCurrent(item, default, default);

    internal static bool CheckCurrent(FileItem item, Span<byte> destination, CancellationToken token) =>
        item.OnShare ? FileShares.CheckCurrent(item, destination, token) : FileOperations.CheckCurrent(item, destination, token);

    // Only direct Files navigation opts into network locations. Resolve
    // mapped letters once, so following a saved row cannot follow a remap.
    internal static FolderListing Browse(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string folder = FileShares.ForNavigation(path);
        if(FileShares.IsServer(folder))return FileShares.ListServer(folder,token);
        return FileShares.IsShare(folder) ? FileShares.List(folder, token) : Read(folder, token);
    }

    internal static string? Preview(FileItem item, CancellationToken token) => FileText.Preview(item, token);

    internal static FolderListing Read(string path, CancellationToken token) => ReadBounded(path, token, Limit);

    internal static FolderListing ReadBounded(string path, CancellationToken token, int limit,
        Action<FileItem>? visit=null,bool includeHidden=false)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Files);
        token.ThrowIfCancellationRequested();
        string folder = Normalize(path);
        if (!Local(new DriveInfo(folder[..3]).DriveType))
            throw new IOException("Choose an available local drive.");
        return FileInventory.ListFolder(folder, token, Math.Clamp(limit, 1, Limit),visit,includeHidden);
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
    // Reuse the search inventory's pinned handle and native metadata format.
    // Browsing lists exactly one folder and includes ordinary project folders
    // such as bin, obj and dot names that the recursive index omits.
    internal static FolderListing ListFolder(string folder, CancellationToken token, int limit,
        Action<FileItem>? visit=null,bool includeHidden=false)
    {
        if(includeHidden && visit==null)throw new InvalidOperationException("A transfer visitor is required.");
        for (int end = 3; end < folder.Length;)
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(folder[..end]) & (Remote | FileAttributes.Directory)) != FileAttributes.Directory)
                throw new IOException("This folder is inside a link or an unavailable location.");
            end = folder.IndexOf('\\', end + 1);
            if (end < 0) break;
        }

        using var handle = Open(folder, directory: true);
        if (!Identify(handle, folder, new char[folder.Length + 5], out var volume, out var info,
                listing:true,diskUsage:includeHidden) || !info.Attributes.HasFlag(FileAttributes.Directory) ||
            (includeHidden && info.Attributes.HasFlag(FileAttributes.System)))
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
                    if (ExcludedAttributes(includeHidden?entry.Attributes & ~FileAttributes.Hidden:entry.Attributes) || entry.Id == Guid.Empty || entry.Length < 0 ||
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
                            { Volume = volume.Volume, FileId = entry.Id, LegacyId = volume.Legacy };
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
