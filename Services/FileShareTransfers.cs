using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    // Consecutive siblings can reuse the same checked parent chain. Release
    // it before changing directories or beginning the verification phase.
    private sealed class ParentPins:IDisposable
    {
        private string? _path;
        private IDisposable? _pins;
        internal void For(string folder,CancellationToken token)
        {
            if(_path==folder)return;
            _pins?.Dispose();
            _pins=Pin(folder,token);
            _path=folder;
        }
        public void Dispose()=>_pins?.Dispose();
    }

    internal static string[] Copy(IReadOnlyList<FileItem> items, string destination, CancellationToken token,
        IProgress<string>? progress)=>Transfer(items,destination,false,token,progress,out _,out _);

    internal static string[] Transfer(IReadOnlyList<FileItem> items,string destination,bool move,
        CancellationToken token,IProgress<string>? progress,out int omitted,out HashSet<string> kept,string[]? reviewed=null,bool project=false)
    {
        omitted=0;
        kept=new(StringComparer.OrdinalIgnoreCase);
        token.ThrowIfCancellationRequested();
        if (items.Count is 0 or > FileBrowser.Limit) throw new ArgumentException("Choose the items to copy.");
        string folder = Normalize(destination);
        if(project && !move)throw new InvalidOperationException("Project transfers require a confirmed move.");
        if(move && (!IsShare(folder) || items.Any(i=>i.OnShare || IsMapped(i.Path))))
            throw new InvalidOperationException("Network moves require a local source and a shared destination.");
        using var destinationLock = Pin(folder, token);
        using var plan=new TransferPlan();
        int skipped=0;
        var results = move?MoveTargets(items,folder,token,reviewed):new string[items.Count];
        progress?.Report("Checking the selection…");
        BuildPlan(items,folder,results,move,plan,token,progress,out skipped,project);
        omitted=skipped;

        // Receipts are produced only for moves, after exclusive creation.
        using var receipts=move?new TransferPlan():null;
        int completed=0;
        long copied=0;
        try
        {
            using var sources=new ParentPins();
            using var targets=new ParentPins();
            foreach(var step in plan.Read(reverse:false))
            {
                token.ThrowIfCancellationRequested();
                string label=$"Copying {completed+1:N0} of {plan.Count:N0}";
                progress?.Report($"{label} · {DriveSpace.Size(copied)} of {DriveSpace.Size(plan.Bytes)}");
                sources.For(Path.GetDirectoryName(step.Source.Path)!,token);
                targets.For(Path.GetDirectoryName(step.Target)!,token);
                CopyOne(step.Source,step.Target,token,progress,label,copied,plan.Bytes,project);
                completed++;
                copied+=step.Source.Size;
                if(receipts!=null)
                {
                    using var output=OpenChecked(step.Target,0,FileShare.ReadWrite,out var info);
                    var created=Inspect(step.Target,info,project);
                    if(created.IsFolder!=step.Source.IsFolder || created.Size!=step.Source.Size)
                        throw new IOException("The copy is incomplete.");
                    receipts.Append(step.Source,step.Target,step.Keep,created);
                }
            }
        }
        catch (Exception e) when (completed > 0 && e is IOException or UnauthorizedAccessException or
            OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            throw new IOException($"Copy stopped after {completed:N0} of {plan.Count:N0} items. " +
                "Already copied items remain at the destination. Source items were left in place.", e);
        }
        if(!move)return results;

        // Finish the entire upload before changing any originals. Work from
        // the leaves up. Windows will refuse removal of a nonempty directory.
        int removed=0;
        try
        {
            using var targets=new ParentPins();
            int checkedCount=0;
            foreach(var step in receipts!.Read(reverse:true))
            {
                token.ThrowIfCancellationRequested();
                checkedCount++;
                if(step.Keep)
                {
                    if(items.Any(row=>row.Path==step.Source.Path))kept.Add(step.Source.Path);
                    continue;
                }
                targets.For(Path.GetDirectoryName(step.Target)!,token);
                progress?.Report($"Verifying and moving {checkedCount:N0} of {plan.Count:N0}");
                FinishUpload(step.Source,step.Created!,step.Target,token,project);
                removed++;
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or
            InvalidOperationException or ArgumentException or NotSupportedException)
        {
            var reason=e is OperationCanceledException?"Cancelled.":e.Message;
            throw new IOException($"{reason} Uploaded {completed:N0} items. Removed {removed:N0} verified local originals. "+
                "Remaining originals are still at the source. Check both folders before retrying.",e);
        }
        return results;
    }

    private static void FinishUpload(FileItem local,FileItem copy,string plannedTarget,CancellationToken token,bool project)
    {
        token.ThrowIfCancellationRequested();
        if(local.OnShare || !copy.OnShare || copy.Path!=plannedTarget || local.IsFolder!=copy.IsFolder ||
           local.Size!=copy.Size || copy.FileId==Guid.Empty || Normalize(copy.Path)!=copy.Path ||
           Path.GetDirectoryName(copy.Path)==null)throw new IOException(Changed);
        using var output=OpenChecked(copy.Path,1,FileShare.Read,out var info);
        var current=Inspect(copy.Path,info,project);
        if((copy.IsFolder?copy with {ModifiedUtc=current.ModifiedUtc}:copy)!=current)throw new IOException(Changed);
        FileOperations.CompleteUpload(local,output,token,project,info.Attributes);
    }

    private static IDisposable Pin(string folder, CancellationToken token)
    {
        if (IsShare(folder))
        {
            var pins = new SharePins();
            try { pins.Add(folder, token); return pins; }
            catch { pins.Dispose(); throw; }
        }
        var local = new FileOperations.DirectoryPins();
        try { local.Add(folder); return local; }
        catch { local.Dispose(); throw; }
    }

    private static void CopyOne(FileItem source,string target,CancellationToken token,IProgress<string>? progress,
        string label,long copied,long total,bool project)
    {
        using var file = OpenChecked(source.Path, 1, FileShare.Read, out var info);
        if ((source.OnShare ? Inspect(source.Path, info) : FileOperations.PickForTransfer(source.Path,project)) != source)
            throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        if (source.IsFolder)
        {
            if (!CreateDirectoryW(Native(target), 0)) throw Error();
            if(project && (info.Attributes&FileAttributes.Hidden)!=0)
            {
                using var pin=OpenChecked(target,1,FileShare.ReadWrite,out var created);
                if(!created.Attributes.HasFlag(FileAttributes.Directory))throw new IOException(Changed);
                if(!created.Attributes.HasFlag(FileAttributes.Hidden) && !SetFileAttributesW(Native(target),FileAttributes.Hidden))
                    throw Error();
            }
            return;
        }

        // Windows copies file streams and metadata and cancels only the
        // in-progress new file. No overwrite or follow-link fallback.
        const uint failIfExists = 1, copyLink = 0x800;
        long last=Environment.TickCount64;
        if (CopyFileExW(Native(source.Path), Native(target),
            (_, transferred, _, _, _, _, _, _, _) =>
            {
                if(token.IsCancellationRequested)return 1u;
                long now=Environment.TickCount64;
                if(now-last>=400)
                {
                    last=now;
                    progress?.Report($"{label} · {DriveSpace.Size(copied+transferred)} of {DriveSpace.Size(total)}");
                }
                return 0u;
            }, 0, 0, failIfExists | copyLink))
            return;
        var error = Error();
        token.ThrowIfCancellationRequested();
        throw error;
    }

    private delegate uint ProgressCallback(long total, long copied, long stream, long transferred,
        uint number, uint reason, nint source, nint target, nint data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, nint security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetFileAttributesW(string path,FileAttributes attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CopyFileExW(string source, string target, ProgressCallback callback, nint data,
        nint cancel, uint flags);
}
