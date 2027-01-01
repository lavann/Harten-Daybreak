using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

internal static partial class FileShares
{
    internal static string ChildPath(string parent,string leaf)
    {
        if(!IsShare(parent)||IsServer(parent)||Normalize(parent)!=parent || string.IsNullOrWhiteSpace(leaf) ||
           leaf.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || leaf is "." or "..")
            throw new ArgumentException("Enter a single name inside a shared folder.");
        var full=Path.Join(parent,leaf);
        if(Normalize(full)!=full)throw new ArgumentException("Invalid network name.");
        return full;
    }
    internal static string[] MakeDirectory(string parent,string leaf,CancellationToken token)
    {
        string target=ChildPath(parent,leaf);
        using var held=HoldParents(parent,token);
        token.ThrowIfCancellationRequested();
        if(!CreateDirectoryW(Native(target),0))throw Error();
        return [target];
    }
    [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)]
    private static extern bool RenameRemote(SafeFileHandle item,int type,byte[] data,int length);

    internal static string[] RenameOne(FileItem row,string name,CancellationToken token)
    {
        if(!row.OnShare || row.ViewOnly || row.FileId==Guid.Empty || Path.GetDirectoryName(row.Path) is not {} parent)
            throw new IOException(Changed);
        var target=ChildPath(parent,name);
        using var held=HoldParents(parent,token);
        using var h=OpenChecked(row.Path,0x10000,FileShare.Read,out var info);
        var actual=Inspect(row.Path,info);
        if(actual.FileId!=row.FileId || actual.Volume!=row.Volume || actual.IsFolder!=row.IsFolder ||
           (!row.IsFolder && (actual.Size!=row.Size || actual.ModifiedUtc!=row.ModifiedUtc)))
            throw new IOException(Changed);
        if(row.Path==target)return [target];
        // FILE_RENAME_INFO, no replace, no second path lookup for the source.
        var path=Native(target);
        int offset=2*IntPtr.Size,start=offset+4;
        byte[] bytes=new byte[start+2*(path.Length+1)];
        BitConverter.TryWriteBytes(bytes.AsSpan(offset),path.Length*2);
        MemoryMarshal.AsBytes(path.AsSpan()).CopyTo(bytes.AsSpan(start));
        token.ThrowIfCancellationRequested();
        if(!RenameRemote(h,3,bytes,bytes.Length))throw Error();
        return [target];
    }
}
