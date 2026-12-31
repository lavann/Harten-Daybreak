using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    // Level 1 only returns the name, type and comment. Do not probe each
    // share for access, create a connection or request server credentials.
    [StructLayout(LayoutKind.Sequential)]
    private struct ShareInfo { internal nint Name; internal uint Type; internal nint Comment; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint NetShareEnum(string server,uint level,out nint buffer,uint size,
        out uint count,out uint total,ref uint resume);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll",ExactSpelling=true)]
    private static extern uint NetApiBufferFree(nint buffer);

    internal static FileItem? ShareRow(string server,string? name,uint type)
    {
        // Only ordinary disk shares. Skip hidden, special, printer and IPC entries.
        if(!IsServer(server) || string.IsNullOrEmpty(name) || name.Length>255 || name.EndsWith('$') ||
           name.AsSpan().IndexOfAny('\\','/')>=0 || (type&0x800000ffu)!=0)return null;
        string path;
        try {path=Normalize(server+"\\"+name);}
        catch(ArgumentException){return null;}
        return new(path,name,true,0,default);
    }

    internal static FolderListing ListServer(string server,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!IsServer(server) || Address(server)!=server)throw new ArgumentException(@"Enter a server such as \\server.");
        var items=new List<FileItem>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint resume=0;
        const uint more=234;
        int stride=Marshal.SizeOf<ShareInfo>(),examined=0;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            uint previous=resume;
            uint status=NetShareEnum(server,1,out var buffer,65536,out var count,out _,ref resume);
            try
            {
                token.ThrowIfCancellationRequested();
                if(status!=0 && status!=more)
                    throw new IOException(@"Couldn’t list shared folders. Enter \\server\share directly. "+
                        new Win32Exception((int)status).Message);
                if((count>0 && buffer==0) || count>65536/stride ||
                    (status==more && (count==0 || resume==previous)))
                    throw new IOException("The server returned an incomplete share list.");
                for(int i=0;i<count;i++)
                {
                    if(++examined>FileBrowser.Limit)return new(server,items.ToArray(),true,0);
                    var info=Marshal.PtrToStructure<ShareInfo>(buffer+i*stride);
                    var row=ShareRow(server,Marshal.PtrToStringUni(info.Name),info.Type);
                    if(row!=null && seen.Add(row.Name))items.Add(row);
                }
            }
            finally{if(buffer!=0)NetApiBufferFree(buffer);}
            if(status!=more)return new(server,items.ToArray(),false,0);
        }
    }
}
