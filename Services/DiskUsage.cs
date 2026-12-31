using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

// Kept separate from FileItem: file identity, equality and operation checks
// must never depend on a transient folder-size estimate.
internal readonly record struct FolderSize(long? Bytes,bool Partial=false)
{
    internal string Label=>Bytes is not long n?"—":(Partial?"≥ ":"")+FileItem.FormatLength(n);
    internal string Hint=>Bytes is not long n?"Folder unavailable. Refresh to retry.":
        Partial?$"At least {n:N0} bytes. Some entries were skipped.":
        $"{n:N0} bytes in local files. Refresh to recalculate.";
}

internal sealed record DriveSpace(string Root,long Total,long Free,long Available)
{
    private static readonly string[] Units=["KiB","MiB","GiB","TiB","PiB","EiB"];
    internal long Used=>Total-Free;
    internal double Fraction=>Total>0?(double)Free/Total:0;
    internal string Caption=>$"{Size(Free)} free of {Size(Total)}";
    internal string Summary=>$"{Root}   {Caption}   ·   {Size(Used)} used"+
        (Available<Free?$"   ·   {Size(Available)} available to you":"");
    internal static string Size(long bytes)
    {
        if(bytes<1024)return $"{bytes:N0} B";
        double n=bytes/1024d;
        int i=0;
        while(n>=1024 && i<Units.Length-1){i++;n/=1024;}
        return $"{n:0.#} {Units[i]}";
    }

    internal static DriveSpace? Read(string root)
    {
        try
        {
            if(root.Length!=3 || !char.IsAsciiLetter(root[0]) || root[1]!=':' || root[2]!='\\' ||
               FileShares.IsMapped(root))return null;
            var drive=new DriveInfo(root);
            if(!FileBrowser.Local(drive.DriveType) || !drive.IsReady)return null;
            long total=drive.TotalSize,free=drive.TotalFreeSpace,available=drive.AvailableFreeSpace;
            return total>0 && free>=0 && free<=total && available>=0 ?
                new(root,total,free,Math.Min(free,available)):null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or
            System.Security.SecurityException or NotSupportedException){return null;}
    }
}

internal sealed record SpaceFilter(string Name,long Minimum,long Maximum)
{
    internal bool Matches(ReadOnlySpan<char> name,long length)=>length>=Minimum && length<=Maximum &&
        (Name.Length==0 || FileSystemName.MatchesSimpleExpression(Name,name,ignoreCase:true));

    internal static SpaceFilter? Parse(string input)
    {
        string name="";
        long min=0,max=long.MaxValue;
        foreach(var piece in input.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            if(piece[0] is not ('<' or '>'))
            {
                if(name!="" || piece.Length>120 || piece.IndexOfAny(['\\','/',':'])>=0)return null;
                name=piece.Contains('*') || piece.Contains('?')?piece:"*"+piece+"*";
                continue;
            }
            var term=piece[1..].ToLowerInvariant();
            int end=0;
            while(end<term.Length && (char.IsAsciiDigit(term[end]) || term[end]=='.'))end++;
            int unit=term[end..] switch
            {
                "" or "b"=>0,"k" or "kb" or "kib"=>1,"m" or "mb" or "mib"=>2,
                "g" or "gb" or "gib"=>3,"t" or "tb" or "tib"=>4,_=>-1
            };
            if(unit<0 || !decimal.TryParse(term[..end],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount)
                || amount>=long.MaxValue/(decimal)(1L<<(10*unit)))return null;
            decimal bytes=amount*(1L<<(10*unit));
            if(piece[0]=='>')min=Math.Max(min,(long)decimal.Floor(bytes)+1);
            else max=Math.Min(max,(long)decimal.Ceiling(bytes)-1);
        }
        return min>max?null:new(name,min,max);
    }
}

internal sealed record SpaceItem(string Name,string? Path,bool Folder,long Bytes,SpaceItem[] Children)
{
    internal long Weight {get;init;}=Bytes;
}
internal sealed record SpaceFrame(SpaceItem[] Items,long Bytes,long Files,long Folders,long Skipped,
    long Repeated,bool IdLimit,bool Partial,bool Finished);

internal readonly record struct SpaceRect(double X,double Y,double Width,double Height)
{
    // Split each group near half its weight on the longest axis. Adjacent
    // tiles share an edge even at fractional DPI or extreme size ratios.
    internal static SpaceRect[] Layout(IReadOnlyList<SpaceItem> items,double width,double height)
    {
        var result=new SpaceRect[items.Count];
        var sums=new decimal[items.Count+1];
        for(int i=0;i<items.Count;i++)sums[i+1]=sums[i]+Math.Max(0,items[i].Weight);
        void Place(int first,int last,SpaceRect box)
        {
            var total=sums[last]-sums[first];
            if(total<=0 || box.Width<=0 || box.Height<=0)return;
            if(last==first+1){result[first]=box;return;}
            int split=first+1;
            while(split+1<last && Math.Abs(sums[split+1]-sums[first]-total/2) <
                Math.Abs(sums[split]-sums[first]-total/2))split++;
            double fraction=(double)((sums[split]-sums[first])/total);
            if(box.Width>=box.Height)
            {
                double part=box.Width*fraction;
                Place(first,split,box with {Width=part});
                Place(split,last,new(box.X+part,box.Y,box.Width-part,box.Height));
            }
            else
            {
                double part=box.Height*fraction;
                Place(first,split,box with {Height=part});
                Place(split,last,new(box.X,box.Y+part,box.Width,box.Height-part));
            }
        }
        Place(0,items.Count,new(0,0,width,height));
        return result;
    }
}

internal static partial class FileInventory
{
    // NTFS returns a 64-bit ID padded with zeros. Keep that common case
    // compact without truncating genuine 128-bit IDs or retaining file names.
    // FAT and exFAT have no hard links and require no such table.
    internal sealed class SpaceIds
    {
        private readonly HashSet<ulong> _compact=[];
        private readonly HashSet<Guid> _wide=[];
        internal bool Limited {get;private set;}
        internal bool Repeated(Guid id)
        {
            var halves=MemoryMarshal.Cast<Guid,ulong>(new ReadOnlySpan<Guid>(in id));
            bool narrow=halves[1]==0;
            if(_compact.Count+_wide.Count*2>=1_500_000)
            {
                if(narrow?_compact.Contains(halves[0]):_wide.Contains(id))return true;
                Limited=true;
                return false;
            }
            return narrow?!_compact.Add(halves[0]):!_wide.Add(id);
        }
    }

    // Keep at most two levels of labels. Zoom scans just the selected subtree.
    // Direct files compete for the largest slots, with all other bytes kept in
    // the parent total. No full-drive filename index or file contents.
    private sealed class SpaceBin(string path,SpaceBin? parent)
    {
        internal long Bytes;
        internal readonly List<SpaceBin> Folders=[];
        private readonly PriorityQueue<SpaceItem,long> _large=new();
        internal void Count(long bytes)
        {
            Bytes=checked(Bytes+bytes);
            parent?.Count(bytes);
        }
        internal void File(string folder,ReadOnlySpan<char> name,long bytes)
        {
            int limit=parent==null?128:12;
            if(_large.Count>=limit)
            {
                if(_large.Peek().Bytes>=bytes)return;
                _large.Dequeue();
            }
            string leaf=name.ToString();
            _large.Enqueue(new(leaf,Path.Join(folder,leaf),false,bytes,[]),bytes);
        }
        private SpaceItem Item()=>new(Path.GetFileName(path),path,true,Bytes,
            parent==null || Folders.Count+_large.Count==0?[]:Items(12));
        internal SpaceItem[] Items(int limit)
        {
            var rows=Folders.Where(f=>f.Bytes>0).OrderByDescending(f=>f.Bytes).Take(limit).Select(f=>f.Item())
                .Concat(_large.UnorderedItems.Select(e=>e.Element)).OrderByDescending(t=>t.Bytes)
                .ThenBy(t=>t.Name,StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
            long rest=Bytes-rows.Sum(row=>row.Bytes);
            if(rest>0)rows.Add(new("Other items",null,false,rest,[]));
            return rows.ToArray();
        }
    }

    private readonly record struct SpaceFolder(string Path,Guid Id,int Depth,SpaceBin Bin,bool Detail);
    internal static SpaceFrame ScanSpace(string start,SpaceFilter filter,CancellationToken token,Action<SpaceFrame>? report=null)
        =>ReadSpace(start,filter,token,report,null);

    internal static FolderSize MeasureFolder(FileItem folder,CancellationToken token,Action<long>? report=null)
    {
        token.ThrowIfCancellationRequested();
        if(!folder.IsFolder || folder.OnShare || folder.FileId==Guid.Empty || folder.Path.Length<=3)return default;
        try
        {
            var result=ReadSpace(folder.Path,null,token,report==null?null:frame=>report(frame.Bytes),folder);
            return new(result.Bytes,result.Skipped!=0 || result.Partial);
        }
        catch(Exception e) when(Unavailable(e) || e is OverflowException or System.ComponentModel.Win32Exception)
        {return default;}
    }

    private static SpaceFrame ReadSpace(string start,SpaceFilter? filter,CancellationToken token,
        Action<SpaceFrame>? report,FileItem? sizeTarget)
    {
        using var cpu=DaybreakCpu.Measure(CpuArea.Files);
        token.ThrowIfCancellationRequested();
        string folder=FileBrowser.Normalize(start);
        if(FileShares.IsMapped(folder) || !FileBrowser.Local(new DriveInfo(folder[..3]).DriveType))
            throw new IOException("Drive unavailable.");
        for(int end=3;end<folder.Length;)
        {
            if((File.GetAttributes(folder[..end]) & (Remote|FileAttributes.Directory))!=FileAttributes.Directory)
                throw new IOException("Linked or offline folder.");
            end=folder.IndexOf('\\',end+1);
            if(end<0)break;
        }
        var root=new SpaceBin(folder,null);
        var pending=new Stack<SpaceFolder>();
        pending.Push(new(folder,Guid.Empty,0,root,sizeTarget==null));
        var ids=sizeTarget==null?new SpaceIds():null;
        var clock=Stopwatch.StartNew();
        long files=0,skipped=0,folders=0,repeated=0;
        int bins=0,queuedChars=folder.Length;
        bool partial=false;
        ulong? volume=null;
        byte[] page=ArrayPool<byte>.Shared.Rent(65536);
        char[] buffer=ArrayPool<char>.Shared.Rent(32776);
        SpaceFrame Frame(bool finished)=>new(sizeTarget==null?root.Items(128):[],root.Bytes,files,folders,skipped,
            repeated,ids?.Limited==true,partial,finished);
        void Update()
        {
            if(report==null || clock.ElapsedMilliseconds<400)return;
            report(Frame(false));
            clock.Restart();
        }
        try
        {
            while(pending.TryPop(out var current))
            {
                token.ThrowIfCancellationRequested();
                Update();
                queuedChars-=current.Path.Length;
                using var handle=Open(current.Path,directory:true);
                if(!Identify(handle,current.Path,buffer,out var identity,out var info,listing:true,diskUsage:true) ||
                   (info.Attributes & FileAttributes.Directory)==0 || (current.Depth!=0 &&
                   (current.Id!=identity.Id || identity.Volume!=volume)))
                {
                    if(current.Depth==0)throw new IOException("Folder unavailable.");
                    skipped++;
                    continue;
                }
                if(current.Depth==0 && sizeTarget!=null &&
                   (identity.Volume!=sizeTarget.Volume || identity.Id!=sizeTarget.FileId || identity.Legacy!=sizeTarget.LegacyId))
                    throw new IOException("Folder replaced.");
                volume??=identity.Volume;
                folders++;
                while(true)
                {
                    token.ThrowIfCancellationRequested();
                    if(!ReadDirectory(handle,identity.DirectoryClass,page,page.Length))
                    {
                        if(Marshal.GetLastPInvokeError()!=18)skipped++;
                        break;
                    }
                    var data=page.AsSpan();
                    bool invalid=false;
                    while(true)
                    {
                        token.ThrowIfCancellationRequested();
                        if(!TryEntry(data,identity.Legacy,out var entry,out var name))
                        {skipped++;invalid=true;break;}
                        if(name is not ("." or ".."))
                        {
                            bool directory=(entry.Attributes&FileAttributes.Directory)!=0;
                            if((entry.Attributes&(Remote|FileAttributes.Device))!=0 ||
                               entry.Id==Guid.Empty || entry.Length<0 || entry.Allocated<0 ||
                               current.Path.Length+1+name.Length>32767 || name.ContainsAny(InvalidChars) ||
                               name[^1] is ' ' or '.')skipped++;
                            else if(directory)
                            {
                                if(current.Depth>=128 || queuedChars+current.Path.Length+name.Length+1>4_000_000 ||
                                   pending.Count>=65_536){partial=true;skipped++;}
                                else
                                {
                                    var path=Path.Join(current.Path,name.ToString());
                                    var bin=current.Bin;
                                    bool detail=current.Detail && current.Depth<2 && bins<8192 &&
                                        (current.Depth==0 || bin.Folders.Count<128);
                                    if(detail)
                                    {
                                        var child=new SpaceBin(path,bin);
                                        bin.Folders.Add(child);
                                        bin=child;
                                        bins++;
                                    }
                                    pending.Push(new(path,entry.Id,current.Depth+1,bin,detail));
                                    queuedChars+=path.Length;
                                }
                            }
                            // The Size column sums file lengths, including small
                            // resident files. It needs neither a map nor an ID set.
                            else if(sizeTarget!=null)root.Count(entry.Length);
                            else if(filter!.Matches(name,entry.Length))
                            {
                                files++;
                                if(entry.Allocated>0)
                                {
                                    if(!identity.Legacy && ids!.Repeated(entry.Id))repeated++;
                                    else
                                    {
                                        current.Bin.Count(entry.Allocated);
                                        if(current.Detail && current.Depth<2)current.Bin.File(current.Path,name,entry.Allocated);
                                    }
                                }
                            }
                        }
                        if(entry.Next==0)break;
                        data=data[entry.Next..];
                    }
                    if(invalid)break;
                    Update();
                }
            }
            token.ThrowIfCancellationRequested();
            return Frame(true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(page,clearArray:true);
            ArrayPool<char>.Shared.Return(buffer,clearArray:true);
        }
    }
}
