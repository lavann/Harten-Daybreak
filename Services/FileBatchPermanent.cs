using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal sealed partial class FileBatch
{
    internal static bool CanPermanentlyDelete(FileItem item)=>item.FileId!=Guid.Empty &&
        !item.OnlineOnly && !item.Cloud && !FileShares.IsServer(item.Path) &&
        Path.GetDirectoryName(item.Path)!=null && item.Name.Length!=0 && Path.GetFileName(item.Path)==item.Name;

    // Only the explicit permanent-delete confirmation calls this operation.
    // Keep parent handles pinned and consume each native directory page as
    // it arrives. Never inventory the tree or retry a deletion by pathname.
    internal string[] PermanentDelete(IReadOnlyList<FileItem> items,CancellationToken token=default,
        IProgress<string>? progress=null)
    {
        _recycledFolders.Clear();
        _relocations.Clear();
        token.ThrowIfCancellationRequested();
        if(items.Count==0)throw new ArgumentException("Select a file or folder.");
        var roots=new HashSet<string>(Paths);
        string? parent=Path.GetDirectoryName(items[0].Path);
        foreach(var row in items)
        {
            if(!CanPermanentlyDelete(row) || !Paths.Equals(parent,Path.GetDirectoryName(row.Path)) || !roots.Add(row.Path))
                throw new IOException("Select individual files or folders from the same location.");
        }
        int removed=0;
        long next=0;
        void Visit(FileItem row,int depth)
        {
            token.ThrowIfCancellationRequested();
            if(depth>=128)throw new IOException("This folder is too deep. Select a subfolder first.");
            if(!CanPermanentlyDelete(row) || FileShares.Normalize(row.Path)!=row.Path ||
                row.OnShare!=items[0].OnShare)
                throw new IOException("Invalid or unavailable item.");
            void Child(FileItem child)=>Visit(child,depth+1);
            if(row.OnShare)FileShares.DeleteChecked(row,Child,token);
            else FileOperations.DeleteChecked(row,Child,token);
            removed++;
            if(depth==0 && row.IsFolder)_recycledFolders.Add(row.Path);
            if(Environment.TickCount64>=next)
            {
                progress?.Report($"Deleted {removed:N0} · {row.Name}");
                next=Environment.TickCount64+100;
            }
        }
        try
        {
            if(parent==null || FileShares.Normalize(parent)!=parent)throw new IOException("Invalid parent folder.");
            using var parents=FileOperations.HoldParents(parent,token);
            foreach(var item in items)Visit(item,0);
            progress?.Report($"Deleted {removed:N0} items.");
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested)
        {throw new IOException($"Cancelled after {removed:N0} deletions. Removed items cannot be restored.");}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {throw new IOException($"{removed:N0} items deleted. {ex.Message}",ex);}
        finally
        {
            if(removed!=0)
            {
                // Undo for an earlier operation must never act on a deleted target.
                _undo.RemoveAll(entry=>entry.Steps.Any(step=>Affected(step.Item.Path)||Affected(step.MoveTo)||Affected(step.OtherDrivePath)));
                _redo.Clear();
            }
        }
        return [];
        bool Affected(string? path)
        {
            if(path==null)return false;
            for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
                if(roots.Contains(p))return true;
            return false;
        }
    }
}

internal static partial class FileOperations
{
    internal static IDisposable HoldParents(string folder,CancellationToken token)
    {
        if(FileShares.IsShare(folder))return FileShares.HoldParents(folder,token);
        if(FileShares.IsMapped(folder))throw new IOException(Changed);
        var pins=new DirectoryPins();
        try{pins.Add(folder);return pins;}
        catch{pins.Dispose();throw;}
    }

    internal static void DeleteChecked(FileItem item,Action<FileItem> child,CancellationToken token)
    {
        if(item.OnShare)throw new IOException(Changed);
        using var handle=Open(item.Path,RenameAccess|(item.LegacyId?0x100u:0),FileShare.Read);
        var basic=Check(handle,item.Path,item.IsFolder);
        if(!LocalFileId.TryRead(handle,out var id) || id.Id!=item.FileId || id.Volume!=item.Volume ||
           id.Legacy!=item.LegacyId || basic.Modified!=item.ModifiedUtc.ToFileTimeUtc() ||
           !ReadStandard(handle,1,out var std,System.Runtime.InteropServices.Marshal.SizeOf<Standard>()) ||
           std.DeletePending!=0 || (!item.IsFolder && std.Size!=item.Size))throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        if(item.IsFolder)
        {
            var listing=FileInventory.ListFolder(item.Path,token,FileBrowser.Limit,child,includeHidden:true,permanent:true);
            if(listing.Skipped!=0 || listing.Truncated)throw new IOException($"Links or unavailable entries remain in {item.Name}.");
        }
        token.ThrowIfCancellationRequested();
        DisposeItem(handle,basic.Attributes,item.LegacyId);
    }

    internal static void DisposeItem(SafeFileHandle handle,FileAttributes attributes,bool legacy)
    {
        if(!attributes.HasFlag(FileAttributes.ReadOnly))
        {
            if(!SetFileInformationByHandle(handle,4,[1],1))throw Failure();
            return;
        }
        if(!legacy)
        {
            if(!SetFileInformationByHandle(handle,21,[0x11,0,0,0],4))throw Failure();
            return;
        }
        // FAT and SMB may lack FileDispositionInfoEx. Use the verified handle
        // only and restore the original attributes if the delete fails.
        void Attributes(FileAttributes flags)
        {
            var bytes=new byte[40];
            BitConverter.TryWriteBytes(bytes.AsSpan(32),(int)(flags==0?FileAttributes.Normal:flags));
            if(!SetFileInformationByHandle(handle,0,bytes,bytes.Length))throw Failure();
        }
        Attributes(attributes&~FileAttributes.ReadOnly);
        if(!SetFileInformationByHandle(handle,4,[1],1))
        {
            var error=Failure();
            Attributes(attributes);
            throw error;
        }
    }
}

internal static partial class FileShares
{
    internal static IDisposable HoldParents(string folder,CancellationToken token)
    {
        var pins=new SharePins();
        try{pins.Add(folder,token);return pins;}
        catch{pins.Dispose();throw;}
    }

    internal static void DeleteChecked(FileItem item,Action<FileItem> child,CancellationToken token)
    {
        if(!item.OnShare || Path.GetDirectoryName(item.Path) is not {} folder || IsServer(folder))throw new IOException(Changed);
        using var h=OpenChecked(item.Path,item.IsFolder?0x10001u:0x10000u,FileShare.Read,out var info);
        void VerifyRow(Details d)
        {
            var row=Row(item.Path,d.Attributes,d.Size,d.Modified,d.Id,d.Volume);
            if(row.FileId!=item.FileId || row.Volume!=item.Volume || row.IsFolder!=item.IsFolder ||
               row.Size!=item.Size || (!item.IsFolder && row.ModifiedUtc!=item.ModifiedUtc))throw new IOException(Changed);
        }
        VerifyRow(info);
        token.ThrowIfCancellationRequested();
        if(item.IsFolder)
        {
            if(info.Modified!=item.ModifiedUtc.ToFileTimeUtc())throw new IOException(Changed);
            var listing=ListPinned(h,item.Path,token,child,permanent:true);
            if(listing.Skipped!=0 || listing.Truncated)throw new IOException($"Links or unavailable entries remain in {item.Name}.");
        }
        token.ThrowIfCancellationRequested();
        if(!info.Attributes.HasFlag(FileAttributes.ReadOnly))
        {
            FileOperations.DisposeItem(h,info.Attributes,false);
            return;
        }
        if(!item.IsFolder && info.Links!=1)throw new IOException("Read-only item has multiple links.");
        h.Dispose();
        using var writable=OpenChecked(item.Path,0x10100,FileShare.Read,out var current);
        VerifyRow(current);
        if(!item.IsFolder && current.Links!=1)throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        FileOperations.DisposeItem(writable,current.Attributes,true);
    }
}
