using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static partial class FileOperations
{
    // Only a confirmed local-to-share move reaches this method. The caller
    // holds the new remote object denying writes and deletes. Keep the original
    // open for the comparison and disposition, never delete by pathname.
    internal static void CompleteUpload(FileItem item,SafeFileHandle remote,CancellationToken token,
        bool project=false,FileAttributes remoteAttributes=0)
    {
        token.ThrowIfCancellationRequested();
        if(item.OnShare || FileShares.IsMapped(item.Path))throw new IOException("A local source is required.");
        using var parents=new DirectoryPins();
        parents.Add(Parent(item));
        const uint writeAttributes=0x100;
        using var source=Open(item.Path,ReadData|RenameAccess|(item.LegacyId && project?writeAttributes:0u),FileShare.Read);
        if(item.IsFolder)
        {
            // Removing the verified children changes the directory timestamp.
            var actual=Check(source,item.Path,true);
            item=item with {ModifiedUtc=DateTime.FromFileTimeUtc(actual.Modified)};
        }
        var info=Verify(source,item,project);
        bool readOnly=(info.Attributes&FileAttributes.ReadOnly)!=0;
        if(info.Attributes.HasFlag(FileAttributes.Encrypted))
            throw new IOException("Encrypted source retained.");
        if(readOnly && (!project || item.IsFolder || !remoteAttributes.HasFlag(FileAttributes.ReadOnly)))
            throw new IOException("Read-only original retained. Check the project transfer option and destination attributes.");
        if(!item.LegacyId)CheckUploadStreams(source,item.IsFolder);
        if(!item.IsFolder)
        {
            if(RandomAccess.GetLength(remote)!=item.Size)throw new IOException("The copied size changed.");
            CompareBytes(source,remote,item.Size,token);
            if(RandomAccess.GetLength(remote)!=item.Size)throw new IOException("The copied size changed.");
        }
        if(Verify(source,item,project).Attributes!=info.Attributes)throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        // FileDispositionInfo cannot remove a nonempty directory. New or
        // excluded children are never traversed during cleanup.
        if(readOnly && item.LegacyId)
        {
            // FAT does not implement FileDispositionInfoEx. Change only
            // the verified handle, and roll back if disposition fails.
            void SetAttributes(FileAttributes attributes)
            {
                byte[] basic=new byte[40];
                BitConverter.TryWriteBytes(basic.AsSpan(32),(int)(attributes==0?FileAttributes.Normal:attributes));
                if(!SetFileInformationByHandle(source,0,basic,basic.Length))throw Failure();
            }
            SetAttributes(info.Attributes & ~FileAttributes.ReadOnly);
            if(!SetFileInformationByHandle(source,4,[1],1))
            {
                var error=Failure();
                SetAttributes(info.Attributes);
                throw error;
            }
        }
        else if(readOnly)
        {
            // FileDispositionInfoEx: DELETE | IGNORE_READONLY_ATTRIBUTE.
            // Never clear protection by path if the filesystem refuses it.
            if(!SetFileInformationByHandle(source,21,[0x11,0,0,0],4))throw Failure();
        }
        else if(!SetFileInformationByHandle(source,4,[1],1))throw Failure();
    }

    // A server can discard alternate streams during an otherwise successful
    // copy. Keep the original whenever there is more than the main data stream.
    private static void CheckUploadStreams(SafeFileHandle handle,bool directory)
    {
        byte[] info=new byte[64];
        if(!ReadStreams(handle,7,info,info.Length))
        {
            if(directory && Marshal.GetLastPInvokeError()==38)return; // ERROR_HANDLE_EOF
            throw new IOException("Couldn’t verify all file streams. The original was retained.");
        }
        int next=BitConverter.ToInt32(info,0),length=BitConverter.ToInt32(info,4);
        if(next!=0 || length!=14 || !MemoryMarshal.Cast<byte,char>(info.AsSpan(24,14)).SequenceEqual("::$DATA"))
            throw new IOException("The source contains extra file streams. The original was retained.");
    }

    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)]
    private static extern bool ReadStreams(SafeFileHandle handle,int kind,[Out] byte[] buffer,int size);
}
