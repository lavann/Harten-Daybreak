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
    // Capture every descendant before the first deletion. The second pass
    // removes only those exact identities, children first, with no path retry.
    internal string[] PermanentDelete(IReadOnlyList<FileItem> items,CancellationToken token=default,
        IProgress<string>? progress=null)
    {
        _recycledFolders.Clear();
        _relocations.Clear();
        token.ThrowIfCancellationRequested();
        if(items.Count==0)throw new ArgumentException("Select a file or folder.");
        using var plan=new FileShares.TransferPlan();
        var roots=new HashSet<string>(Paths);
        string? parent=Path.GetDirectoryName(items[0].Path);
        foreach(var row in items)
        {
            if(!CanPermanentlyDelete(row) || !Paths.Equals(parent,Path.GetDirectoryName(row.Path)) || !roots.Add(row.Path))
                throw new IOException("Select individual files or folders from the same location.");
        }
        void Check(FileItem row,bool remove)
        {
            token.ThrowIfCancellationRequested();
            if(!CanPermanentlyDelete(row) || FileShares.Normalize(row.Path)!=row.Path)
                throw new IOException("Invalid or unavailable item.");
            if(row.OnShare)FileShares.DeleteChecked(row,remove,token);
            else FileOperations.DeleteChecked(row,remove,token);
        }
        void Visit(FileItem row,int depth)
        {
            if(depth>=128)throw new IOException("This folder is too deep. Select a subfolder first.");
            Check(row,false);
            plan.Append(row,"");
            if(plan.Count%128==0)progress?.Report($"Checking {plan.Count:N0} items…");
            if(!row.IsFolder)return;
            void Child(FileItem child)=>Visit(child,depth+1);
            var listing=row.OnShare ? FileShares.List(row.Path,token,Child,permanent:true) :
                FileInventory.ListFolder(row.Path,token,FileBrowser.Limit,Child,includeHidden:true,permanent:true);
            if(listing.Skipped!=0 || listing.Truncated)
                throw new IOException($"Check {row.Name} for links, online-only or inaccessible entries.");
            Check(row,false);
        }
        int removed=0;
        try
        {
            foreach(var item in items)Visit(item,0);
            foreach(var (row,_,_,_) in plan.Read(reverse:true))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Permanently deleting {removed+1:N0} of {plan.Count:N0} · {row.Name}");
                Check(row,true);
                removed++;
                if(row.IsFolder && roots.Contains(row.Path))_recycledFolders.Add(row.Path);
            }
        }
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
    internal static void DeleteChecked(FileItem item,bool remove,CancellationToken token)
    {
        if(item.OnShare || FileShares.IsMapped(item.Path))throw new IOException(Changed);
        using var pins=new DirectoryPins();
        pins.Add(Parent(item));
        using var handle=Open(item.Path,RenameAccess|(item.LegacyId?0x100u:0),FileShare.Read);
        var basic=Check(handle,item.Path,item.IsFolder);
        if(!LocalFileId.TryRead(handle,out var id) || id.Id!=item.FileId || id.Volume!=item.Volume ||
           id.Legacy!=item.LegacyId || ((!remove || !item.IsFolder) && basic.Modified!=item.ModifiedUtc.ToFileTimeUtc()) ||
           !ReadStandard(handle,1,out var std,System.Runtime.InteropServices.Marshal.SizeOf<Standard>()) ||
           std.DeletePending!=0 || (!item.IsFolder && std.Size!=item.Size))throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        if(remove)DisposeItem(handle,basic.Attributes,item.LegacyId);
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
    internal static void DeleteChecked(FileItem item,bool remove,CancellationToken token)
    {
        if(!item.OnShare || Path.GetDirectoryName(item.Path) is not {} folder || IsServer(folder))throw new IOException(Changed);
        using var pins=new SharePins();
        pins.Add(folder,token);
        using var h=OpenChecked(item.Path,0x10000,FileShare.Read,out var info);
        void VerifyRow(Details d)
        {
            var row=Row(item.Path,d.Attributes,d.Size,d.Modified,d.Id,d.Volume);
            if(row.FileId!=item.FileId || row.Volume!=item.Volume || row.IsFolder!=item.IsFolder ||
               row.Size!=item.Size || ((!remove||!item.IsFolder) && row.ModifiedUtc!=item.ModifiedUtc))throw new IOException(Changed);
        }
        VerifyRow(info);
        token.ThrowIfCancellationRequested();
        if(!remove)return;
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
