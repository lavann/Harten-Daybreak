using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Daybreak;

internal sealed partial class FileBatch
{
    // Do not produce a plausible but partial copy of a project. A hidden,
    // unavailable, linked, or omitted child stops the inventory before copying.
    private static List<FileItem> Tree(FileItem root, CancellationToken token)
    {
        const int limit = 100_000, maxChars = 32 * 1024 * 1024;
        CheckCurrent(root);
        var result = new List<FileItem> { root };
        int chars = root.Path.Length;
        for (int n = 0; n < result.Count; n++)
        {
            token.ThrowIfCancellationRequested();
            var item = result[n] = n == 0 ? root : RefreshFolder(result[n]);
            if (!item.IsFolder) continue;
            using var pins = new FileOperations.DirectoryPins();
            pins.Add(item.Path);
            CheckCurrent(item);
            var folder = FileBrowser.Read(item.Path, token);
            if (folder.Skipped != 0 || folder.Truncated)
                throw new IOException("A folder contains hidden, linked, unavailable or unlisted items. Choose a smaller selection.");
            if (result.Count + folder.Items.Length > limit ||
                (chars += folder.Items.Sum(child => child.Path.Length)) > maxChars)
                throw new IOException("The folder is too large for one operation. Choose a smaller selection.");
            result.AddRange(folder.Items.OrderBy(child => child.Name, StringComparer.Ordinal));
        }
        return result;
    }

    private static string Digest(List<FileItem> tree)
    {
        // Capture subtree identities and file versions, not names alone.
        // Parent directory times naturally change as descendants are restored.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var item in tree)
        {
            var relative = item.Path[tree[0].Path.Length..];
            hash.AppendData(Encoding.Unicode.GetBytes(relative + "\0"));
            hash.AppendData(BitConverter.GetBytes(item.Volume));
            hash.AppendData(item.FileId.ToByteArray());
            hash.AppendData(BitConverter.GetBytes(item.IsFolder ? -1L : item.Size));
            if (!item.IsFolder) hash.AppendData(BitConverter.GetBytes(item.ModifiedUtc.Ticks));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string? Signature(FileItem item, CancellationToken token) =>
        item.IsFolder ? Digest(Tree(item, token)) : null;

    private static FileItem CheckSignature(Step step, CancellationToken token)
    {
        // Undoing a child operation changes the parent directory's timestamp.
        // Compare the complete tree and identity rather than that timestamp.
        var current = step.Tree != null ? RefreshFolder(step.Item) : step.Item;
        CheckCurrent(current);
        if (step.Tree != null && step.Tree != Signature(current, token))
            throw new IOException("The folder contents changed. Daybreak left the folder untouched.");
        return current;
    }

    private static void CopyTree(FileItem root, string target, bool moving, List<Step> steps,
        CancellationToken token, IProgress<string>? progress)
    {
        var source = Tree(root, token);
        var copies = new List<FileItem>(source.Count);
        var folders = new Dictionary<string,FileItem>(Paths);
        string destination = Path.GetDirectoryName(target)!;
        FileOperations.DirectoryPins? pins = null;
        string? pinned = null;
        try
        {
            for (int i = 0; i < source.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = source[i];
                if (i == 0 || i % 32 == 0 || i == source.Count - 1)
                    progress?.Report($"Copying {i + 1:N0} of {source.Count:N0} · {item.Name}");
                string folder = i == 0 ? destination : Path.GetDirectoryName(target + item.Path[root.Path.Length..])!;
                if (i != 0 && pinned != folder)
                {
                    pins?.Dispose();
                    pins = new FileOperations.DirectoryPins();
                    pins.Add(folder);
                    if (!folders.TryGetValue(folder, out var expected) || RefreshFolder(expected) != Pick(folder))
                        throw new IOException("The destination folder changed.");
                    pinned = folder;
                }
                string name=i==0?Path.GetFileName(target):item.Name;
                string path = item.IsFolder ? FileOperations.CreateFolder(folder, name) :
                    FileOperations.CopyAs(item, folder, name, token);
                var copy = Pick(path);
                if (copy.IsFolder != item.IsFolder || copy.Size != item.Size) throw new IOException("The copy is incomplete.");
                copies.Add(copy);
                if (copy.IsFolder) folders.Add(copy.Path, copy);
            }
        }
        finally
        {
            pins?.Dispose();
            if (copies.Count > 0)
            {
                var created = Pick(target);
                if (created.FileId != copies[0].FileId || created.Volume != copies[0].Volume)
                    throw new IOException("The destination changed. Inspect the copy before continuing.");
                // Restrict Undo to the exact items created, including a cancelled
                // copy. Never include a file added by another application.
                steps.Add(new(created, Tree: root.IsFolder ? Digest(copies) : null));
            }
        }

        // Cross-drive move: retain both copies until every file's contents and
        // the complete source/destination inventories have been revalidated.
        if (!moving) return;
        progress?.Report("Verifying the copy before recycling the original…");
        for (int i = 0; i < source.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!source[i].IsFolder) FileOperations.CompareFiles(source[i], copies[i], token);
        }
        var original = new Step(root, Tree: root.IsFolder ? Digest(source) : null);
        CheckSignature(original, token);
        CheckSignature(steps[^1], token);
        var recycled = FileRecycle.Send(root, token);
        steps[^1] = steps[^1] with { OtherDrivePath = root.Path };
        steps.Add(original with { Bin = recycled, OtherDrivePath = target });
    }
}

internal static partial class FileOperations
{
    internal static void CompareFiles(FileItem source, FileItem copy, CancellationToken token)
    {
        if (source.Size != copy.Size) throw new IOException("The copy has a different size.");
        using var pins = new DirectoryPins();
        pins.Add(Parent(source));
        pins.Add(Parent(copy));
        using var input = Open(source.Path, ReadData, FileShare.Read);
        using var output = Open(copy.Path, ReadData, FileShare.Read);
        Verify(input, source);
        Verify(output, copy);
        CompareBytes(input,output,source.Size,token);
    }

    private static void CompareBytes(Microsoft.Win32.SafeHandles.SafeFileHandle input,
        Microsoft.Win32.SafeHandles.SafeFileHandle output,long length,CancellationToken token)
    {
        if(!SameBytes(input,output,length,token))
            throw new IOException("The copy could not be verified. Both items were retained.");
    }

    internal static bool SameBytes(Microsoft.Win32.SafeHandles.SafeFileHandle input,
        Microsoft.Win32.SafeHandles.SafeFileHandle output,long length,CancellationToken token,Action<long>? progress=null)
    {
        const int block=256*1024;
        var pool=System.Buffers.ArrayPool<byte>.Shared;
        byte[] a=pool.Rent((int)Math.Min(length,block)),b=pool.Rent((int)Math.Min(length,block));
        try
        {
            for(long pos=0;pos<length;)
            {
                token.ThrowIfCancellationRequested();
                int bytes=(int)Math.Min(length-pos,block);
                if(RandomAccess.Read(input,a.AsSpan(0,bytes),pos)!=bytes ||
                   RandomAccess.Read(output,b.AsSpan(0,bytes),pos)!=bytes)
                    throw new IOException("A full read could not be verified. Both items were retained.");
                if(!a.AsSpan(0,bytes).SequenceEqual(b.AsSpan(0,bytes)))return false;
                pos+=bytes;
                progress?.Invoke(pos);
            }
            return true;
        }
        finally{pool.Return(a,true);pool.Return(b,true);}
    }
}
