using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record TransferReceipt(string[] Sources,string Destination,bool Move,int Next=0,bool KeepBoth=false)
{
    internal bool Valid=>Sources is {Length:>0 and <=10000} && Next>=0 && Next<=Sources.Length &&
        Safe(Destination,false) && Sources.All(s=>Safe(s,true) &&
            !Destination.Equals(s,StringComparison.OrdinalIgnoreCase) &&
            !Destination.StartsWith(s+"\\",StringComparison.OrdinalIgnoreCase)) &&
        Sources.Distinct(StringComparer.OrdinalIgnoreCase).Count()==Sources.Length;
    private static bool Safe(string? s,bool child)
    {
        if(string.IsNullOrWhiteSpace(s)||s.Length>32758||s.Any(char.IsControl))return false;
        try {return FileShares.Normalize(s)==s && (!child||Path.GetDirectoryName(s)!=null);}
        catch(ArgumentException){return false;}
    }
    public bool CheckContents {get;init;}
    public string[]? Snapshots {get;init;}
    public Guid Job {get;init;}
    public TransferIdentity?[]? Originals {get;init;}
    public TransferIdentity? Target {get;init;}
    public bool Uncertain {get;init;}
    internal static FileStream Claim(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
    }
    internal TransferReceipt Save(string path,CancellationToken token=default)
    {
        if(!Valid)throw new InvalidDataException("Check the source and destination paths.");
        var job=this with {Job=Guid.NewGuid(),Originals=Sources.Select(s=>TransferIdentity.Read(s,false)).ToArray(),
            Target=TransferIdentity.Read(Destination,true),
            Snapshots=CheckContents?Sources.Select(s=>TransferSnapshot.Capture(s,token)).ToArray():null};
        var bytes=JsonSerializer.SerializeToUtf8Bytes(job);
        if(bytes.Length>8388608)throw new IOException("Too many paths to record in one job.");
        token.ThrowIfCancellationRequested();
        job.Checkpoint(path);
        LaptopProfiles.Atomic(Path.GetDirectoryName(path)!,Path.GetFileName(path),bytes);
        return job;
    }
    internal static TransferReceipt Read(string path)
    {
        TransferReceipt? job;
        try{job=JsonSerializer.Deserialize<TransferReceipt>(LaptopProfiles.ReadBounded(path,8388608));}
        catch(JsonException e){throw new InvalidDataException("Damaged transfer record.",e);}
        if(job?.Valid!=true || job.Job==Guid.Empty || job.Originals?.Length!=job.Sources.Length)
            throw new InvalidDataException("No saved identities. Review both locations and start a new selection.");
        if(job.CheckContents && job.Snapshots?.Length!=job.Sources.Length)throw new InvalidDataException("Missing source snapshots.");
        if(!File.Exists(path+".step"))throw new InvalidDataException("Missing transfer position. Check both locations.");
        var bytes=LaptopProfiles.ReadBounded(path+".step",21);
        if(bytes.Length!=21 || new Guid(bytes.AsSpan(0,16))!=job.Job || bytes[20]>1)
            throw new InvalidDataException("Incomplete transfer position.");
        int next=BitConverter.ToInt32(bytes,16);
        if(next<job.Next || next>=job.Sources.Length)throw new InvalidDataException("Invalid transfer position.");
        return job with {Next=next,Uncertain=bytes[20]!=0};
    }
    internal TransferReceipt Recheck(string path)
    {
        var current=Read(path);
        if(Job!=current.Job || Next!=current.Next || Uncertain!=current.Uncertain ||
            Move!=current.Move || Destination!=current.Destination || !Sources.SequenceEqual(current.Sources))
            throw new IOException("Transfer changed. Review the remaining items again.");
        return current;
    }
    internal void BeginItem(string path,bool recovering,CancellationToken token=default)
    {
        if(Uncertain)throw new IOException("Unconfirmed item. Inspect both locations before continuing.");
        var source=Originals![Next];
        if((recovering && (source==null || Target==null)) ||
           (source!=null && TransferIdentity.Read(Sources[Next],false)!=source) ||
           (Target!=null && TransferIdentity.Read(Destination,true)!=Target))
            throw new IOException("Source or destination changed or cannot be verified. Select the item again.");
        if(CheckContents && recovering && TransferSnapshot.Capture(Sources[Next],token)!=Snapshots![Next])
            throw new IOException("Source contents changed. Review the folder and make a new selection.");
        token.ThrowIfCancellationRequested();
        Checkpoint(path,true);
    }
    internal void Checkpoint(string path,bool pending=false)
    {
        if(Next<0 || Next>=Sources.Length || Job==Guid.Empty)throw new InvalidDataException();
        byte[] state=new byte[21];
        Job.TryWriteBytes(state);
        BitConverter.TryWriteBytes(state.AsSpan(16),Next);
        state[20]=(byte)(pending?1:0);
        LaptopProfiles.Atomic(Path.GetDirectoryName(path)!,Path.GetFileName(path)+".step",state);
    }
    internal static void Forget(string path)
    {
        File.Delete(path);
        File.Delete(path+".step");
    }
}

internal sealed record TransferIdentity(uint Volume,ulong Index,long Created,long Changed,ulong Size,uint Kind)
{
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    private struct Info
    {
        public uint Attributes;
        public long Created,Access,Written;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,nint sa,uint creation,uint flags,nint template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h,out Info info);
    internal static TransferIdentity? Read(string path,bool destination)
    {
        using var file=CreateFileW(path,0,7,0,3,0x02000000u|(destination?0u:0x00200000u),0);
        if(file.IsInvalid || !GetFileInformationByHandle(file,out var info))return null;
        ulong index=((ulong)info.IndexHigh<<32)|info.IndexLow;
        if(index==0 || index==ulong.MaxValue || info.Created==0)return null;
        return new(info.Volume,index,info.Created,destination?0:info.Written,
            destination?0:((ulong)info.SizeHigh<<32)|info.SizeLow,info.Attributes&0x410);
    }
}

// Windows owns per-file conflict, merge, retry, progress and elevation UI.
// Run the shell operation on an STA separate from the browsing dispatcher.
internal static class WindowsTransfer
{
    [ComImport,Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class FileOperation { }
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOperation
    {
        void Advise();void Unadvise();void SetOperationFlags(uint flags);void SetProgressMessage();void SetProgressDialog();
        void SetProperties();void SetOwnerWindow(nint hwnd);void ApplyPropertiesToItem();void ApplyPropertiesToItems();
        void RenameItem();void RenameItems();
        void MoveItem(nint item,nint folder,[MarshalAs(UnmanagedType.LPWStr)] string? name,nint sink);
        void MoveItems();
        void CopyItem(nint item,nint folder,[MarshalAs(UnmanagedType.LPWStr)] string? name,nint sink);
        void CopyItems();void DeleteItem();void DeleteItems();void NewItem();void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    private static extern void SHCreateItemFromParsingName(string path,nint context,ref Guid iid,out nint result);

    internal static Task<bool> Run(string source,string destination,bool move,bool keepBoth=false)
    {
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            nint file=0,folder=0;
            IOperation? op=null;
            try
            {
                if(!new TransferReceipt([source],destination,move).Valid)
                    throw new IOException("Select a different destination.");
                if(!File.Exists(source)&&!Directory.Exists(source))throw new IOException("Source unavailable.");
                if(!Directory.Exists(destination))throw new IOException("Destination unavailable.");
                if(move && string.Equals(Path.GetDirectoryName(source),destination,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("This item is already here.");
                var iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                SHCreateItemFromParsingName(source,0,ref iid,out file);
                SHCreateItemFromParsingName(destination,0,ref iid,out folder);
                op=(IOperation)new FileOperation();
                // No unattended replacement. Opt into collision renaming only on request.
                op.SetOperationFlags(0x240u | (keepBoth?8u:0));
                if(move)op.MoveItem(file,folder,null,0);
                else op.CopyItem(file,folder,null,0);
                op.PerformOperations();
                op.GetAnyOperationsAborted(out bool aborted);
                completion.TrySetResult(!aborted);
            }
            catch(Exception e) when(e is not OutOfMemoryException){completion.TrySetException(e);}
            finally
            {
                if(op!=null)Marshal.FinalReleaseComObject(op);
                if(file!=0)Marshal.Release(file);
                if(folder!=0)Marshal.Release(folder);
            }
        }){IsBackground=true,Name="Daybreak Windows file transfer"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
