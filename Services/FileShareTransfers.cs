using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    private sealed class TransferStep(FileItem source,string target)
    {
        internal readonly FileItem Source=source;
        internal readonly string Target=target;
        internal FileItem? Created;
        internal bool KeepFolder;
    }

    internal static string[] Copy(IReadOnlyList<FileItem> items, string destination, CancellationToken token,
        IProgress<string>? progress)=>Transfer(items,destination,false,token,progress,out _,out _);

    internal static string[] Transfer(IReadOnlyList<FileItem> items,string destination,bool move,
        CancellationToken token,IProgress<string>? progress,out int omitted,out HashSet<string> kept,string[]? reviewed=null)
    {
        omitted=0;
        kept=new(StringComparer.OrdinalIgnoreCase);
        token.ThrowIfCancellationRequested();
        if (items.Count is 0 or > FileBrowser.Limit) throw new ArgumentException("Choose the items to copy.");
        string folder = Normalize(destination);
        if(move && (!IsShare(folder) || items.Any(i=>i.OnShare || IsMapped(i.Path))))
            throw new InvalidOperationException("Network moves require a local source and a shared destination.");
        using var destinationLock = Pin(folder, token);
        var plan = new List<TransferStep>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = move?MoveTargets(items,folder,token,reviewed):new string[items.Count];
        int chars = 0,skipped=0;

        string Plan(FileItem item, string parent, int depth,string? chosen=null)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 32 || plan.Count >= FileBrowser.Limit ||
                (chars += parent.Length + item.Path.Length + item.Name.Length) > MaxPathChars)
                throw new IOException("The selection is too large or too deep. Copy fewer folders at a time.");
            if (item.FileId == Guid.Empty || item.Name.Length == 0 || Normalize(item.Path) != item.Path ||
                Path.GetDirectoryName(item.Path) == null || Path.GetFileName(item.Path) != item.Name)
                throw new IOException(Changed);
            string target = chosen??Normalize(Path.Join(parent, item.Name));
            if (!sources.Add(item.Path) || !reserved.Add(target) || target.Equals(item.Path, StringComparison.OrdinalIgnoreCase) ||
                (item.IsFolder && target.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose distinct names and a destination outside the source folder.");
            if (depth == 0 && (File.Exists(target) || Directory.Exists(target)))
                throw new IOException("That name already exists in the destination.");
            if (item.IsFolder)
            {
                // Directory enumeration can lag changes to children. Require
                // the exact object, then use its fresh timestamp for the plan.
                var current = item.OnShare ? Pick(item.Path) : FileOperations.Pick(item.Path);
                if (item with { ModifiedUtc = current.ModifiedUtc } != current) throw new IOException(Changed);
                item = current;
            }
            var step=new TransferStep(item,target);
            plan.Add(step);
            if (item.IsFolder)
            {
                using var parents=Pin(Path.GetDirectoryName(item.Path)!, token);
                var children = item.OnShare ? List(item.Path, token) : FileBrowser.Read(item.Path, token);
                if (children.Truncated)
                    throw new IOException("The folder listing is incomplete. Select smaller groups of items.");
                int before=skipped;
                skipped=checked(skipped+children.Skipped);
                foreach (var child in children.Items) Plan(child, target, depth + 1);
                // A skipped entry keeps its entire ancestor chain in place.
                step.KeepFolder=skipped!=before;
            }
            return target;
        }

        progress?.Report("Checking the selection…");
        for (int i = 0; i < items.Count; i++) results[i] = Plan(items[i], folder, 0,move?results[i]:null);
        omitted=skipped;

        int completed = 0;
        try
        {
            foreach (var step in plan)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Copying {completed + 1:N0} of {plan.Count:N0}");
                CopyOne(step.Source,step.Target,token);
                completed++;
                if(move)step.Created=Pick(step.Target);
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
            for(int i=plan.Count-1;i>=0;i--)
            {
                token.ThrowIfCancellationRequested();
                var step=plan[i];
                if(step.KeepFolder){kept.Add(step.Source.Path);continue;}
                progress?.Report($"Verifying and moving {plan.Count-i:N0} of {plan.Count:N0}");
                FinishUpload(step.Source,step.Created!,step.Target,token);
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

    private static void FinishUpload(FileItem local,FileItem copy,string plannedTarget,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(local.OnShare || !copy.OnShare || copy.Path!=plannedTarget || local.IsFolder!=copy.IsFolder ||
           local.Size!=copy.Size || copy.FileId==Guid.Empty || Normalize(copy.Path)!=copy.Path ||
           Path.GetDirectoryName(copy.Path) is not {} directory)throw new IOException(Changed);
        using var pins=new SharePins();
        pins.Add(directory,token);
        using var output=OpenChecked(copy.Path,1,FileShare.Read,out var info);
        var current=Inspect(copy.Path,info);
        if((copy.IsFolder?copy with {ModifiedUtc=current.ModifiedUtc}:copy)!=current)throw new IOException(Changed);
        FileOperations.CompleteUpload(local,output,token);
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

    private static void CopyOne(FileItem source, string target, CancellationToken token)
    {
        using var parents = Pin(Path.GetDirectoryName(source.Path)!, token);
        using var destination = Pin(Path.GetDirectoryName(target)!, token);
        using var file = OpenChecked(source.Path, 1, FileShare.Read, out var info);
        if ((source.OnShare ? Inspect(source.Path, info) : FileOperations.Pick(source.Path)) != source)
            throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        if (source.IsFolder)
        {
            if (!CreateDirectoryW(Native(target), 0)) throw Error();
            return;
        }

        // Windows copies file streams and metadata and cancels only the
        // in-progress new file. No overwrite or follow-link fallback.
        const uint failIfExists = 1, copyLink = 0x800;
        if (CopyFileExW(Native(source.Path), Native(target),
            (_, _, _, _, _, _, _, _, _) => token.IsCancellationRequested ? 1u : 0u, 0, 0, failIfExists | copyLink))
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
    private static extern bool CopyFileExW(string source, string target, ProgressCallback callback, nint data,
        nint cancel, uint flags);
}
