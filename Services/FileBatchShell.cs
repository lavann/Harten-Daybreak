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
    internal void Save(string path)
    {
        if(!Valid)throw new InvalidDataException("Check the source and destination paths.");
        var bytes=JsonSerializer.SerializeToUtf8Bytes(this);
        if(bytes.Length>8388608)throw new IOException("Too many paths to record in one job.");
        LaptopProfiles.Atomic(Path.GetDirectoryName(path)!,Path.GetFileName(path),bytes);
    }
    internal static TransferReceipt Read(string path)
    {
        var job=JsonSerializer.Deserialize<TransferReceipt>(LaptopProfiles.ReadBounded(path,8388608));
        if(job?.Valid!=true)throw new InvalidDataException("Incomplete transfer record.");
        if(!File.Exists(path+".step"))return job;
        var bytes=LaptopProfiles.ReadBounded(path+".step",4);
        if(bytes.Length!=4)throw new InvalidDataException("Incomplete transfer position.");
        int next=BitConverter.ToInt32(bytes);
        if(next<job.Next || next>=job.Sources.Length)throw new InvalidDataException("Invalid transfer position.");
        return job with {Next=next};
    }

    // Avoid serialising the entire path list for each selection in a large job.
    internal void Checkpoint(string path)
    {
        if(Next<0 || Next>=Sources.Length)throw new InvalidDataException();
        LaptopProfiles.Atomic(Path.GetDirectoryName(path)!,Path.GetFileName(path)+".step",BitConverter.GetBytes(Next));
    }

    internal static void Forget(string path)
    {
        File.Delete(path);
        File.Delete(path+".step");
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
