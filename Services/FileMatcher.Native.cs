using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NativeRow = Daybreak.NativeFileSearch.Row;

namespace Daybreak;

internal sealed partial class FileMatcher
{
    private readonly Packed? _packed;

    // Native code only sees validated name/path data. It cannot select folders,
    // read documents, change the result limit or decide what gets opened.
    private sealed class Packed(NativeFileSearch engine, SearchFile[] files, NativeRow[] rows, byte[] bytes,
        Dictionary<int,Entry> unicode)
    {
        internal SearchFile[] Files => files;
        private FileMatcher? _standard;
        private const int Batch = 1024;
        private static readonly string[] Reasons = ["Exact name","Exact stem","Starts with","Word","Contains",
            "Initials","Similar spelling","Letters in order","Recent","Filter","Path","Folder","Phrase",
            "Matched words","Name and folder"];

        internal static Packed? Create(NativeFileSearch api,IReadOnlyList<SearchFile> source,CancellationToken token)
        {
            if (source.Count>FileInventory.MaxFiles) return null;
            var files=source.ToArray();
            var rows=new NativeRow[files.Length];
            var unicode=new Dictionary<int,Entry>();
            int size=0;
            for (int i=0;i<files.Length;i++)
            {
                if ((i&127)==0) token.ThrowIfCancellationRequested();
                var file=files[i];
                var path=file.FullPath.AsSpan();
                int length=System.IO.Path.GetFileName(path).Length;
                int end=path.Length-length;
                if (length is 0 or >255 || end>ushort.MaxValue || !Ascii.IsValid(path))
                {
                    unicode.Add(i,Prepare(file));
                    continue;
                }
                var root=file.Root.AsSpan().TrimEnd('\\');
                int start=root.Length==2 ? 3 : root.LastIndexOf('\\')+1;
                rows[i]=new NativeRow{Start=(uint)size,Directory=(ushort)end,Length=(ushort)length,
                    Scope=(ushort)Math.Min(start,end)};
                size+=path.Length+length*2;
                if (size>96*1024*1024) return null;
            }
            if (size==0) return null;
            var bytes=new byte[size];
            for (int i=0;i<files.Length;i++)
            {
                if ((i&127)==0) token.ThrowIfCancellationRequested();
                if (rows[i].Length>0 && Ascii.FromUtf16(files[i].FullPath,bytes.AsSpan((int)rows[i].Start),out _)!=OperationStatus.Done)
                    return null;
            }
            for (int start=0;start<rows.Length;start+=Batch)
            {
                token.ThrowIfCancellationRequested();
                if (!api.Prepare(rows.AsSpan(start,Math.Min(Batch,rows.Length-start)),bytes)) return null;
            }
            return new(api,files,rows,bytes,unicode);
        }

        internal FileMatcher? Patch(Dictionary<string, SearchFile?> updates,CancellationToken token)
        {
            // Content edits leave the packed paths and word boundaries intact.
            // Publish a fresh array of file identities, keeping live readers isolated.
            var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next=new SearchFile[files.Length];
            int used=0;
            bool sameNames=true;
            for(int i=0;i<files.Length;i++)
            {
                if ((i&127)==0) token.ThrowIfCancellationRequested();
                var current=files[i];
                if (updates.TryGetValue(current.FullPath,out var changed))
                {
                    if (!found.Add(current.FullPath)) return null;
                    if (changed==null) { sameNames=false; continue; }
                    if (changed.FullPath!=current.FullPath || changed.Root!=current.Root) sameNames=false;
                    current=changed;
                }
                next[used++]=current;
            }
            if (sameNames && found.Count==updates.Count)
                return new FileMatcher(new Packed(engine,next,rows,bytes,unicode));
            var rebuilt=new List<SearchFile>(used+updates.Count);
            for (int i=0;i<used;i++) rebuilt.Add(next[i]);
            foreach (var (path,change) in updates)
            {
                if (found.Contains(path)) continue;
                if (change==null) return null;
                rebuilt.Add(change);
            }
            return rebuilt.Count>FileInventory.MaxFiles ? null : new FileMatcher(rebuilt,token);
        }

        private static byte[] Encode(Term[] filters,Term[] words,string phrase)
        {
            int count=filters.Length+words.Length;
            var data=new byte[2+count*4+filters.Sum(t=>t.Text.Length)+words.Sum(t=>t.Text.Length)+phrase.Length];
            data[0]=(byte)filters.Length;
            data[1]=(byte)count;
            int at=2;
            foreach(var terms in new[]{filters,words})
                foreach(var t in terms)
                {
                    data[at++]=(byte)((int)t.Field | (t.Negative?4:0) | (t.Literal?8:0));
                    data[at++]=(byte)t.Edits;
                    data[at++]=(byte)t.Text.Length;
                    data[at++]=(byte)(t.Text.Length>>8);
                    at+=Encoding.ASCII.GetBytes(t.Text,data.AsSpan(at));
                }
            Encoding.ASCII.GetBytes(phrase,data.AsSpan(at));
            return data;
        }

        private sealed class Results(int capacity)
        {
            internal int Total;
            internal readonly PriorityQueue<string,Rank> Best=new(capacity);
            internal void Keep(string reason,Rank rank)
            {
                if (Best.Count<capacity) Best.Enqueue(reason,rank);
                else if (capacity!=0) Best.EnqueueDequeue(reason,rank);
            }
        }

        internal FileMatches Find(string query,Term[] words,Term[] filters,string phrase,int limit,CancellationToken token)
        {
            FileMatches Fallback()
            {
                // Reuse this generation's reference index for subsequent Unicode
                // keystrokes. A cancelled construction can never poison the cache.
                var standard=Volatile.Read(ref _standard);
                if (standard==null)
                {
                    var candidate=new FileMatcher(files,token,native:false);
                    standard=Interlocked.CompareExchange(ref _standard,candidate,null)??candidate;
                }
                return standard.Find(query,limit,token);
            }
            if (!Ascii.IsValid(query)) return Fallback();
            var request=Encode(filters,words,phrase);
            int capacity=Math.Clamp(limit,0,files.Length);
            int workers=Math.Clamp(files.Length/12000,1,Math.Min(Environment.ProcessorCount,8));
            // Bound outstanding work and temporary result storage. Each worker owns
            // its queue, with the same tie-breaker as the single-threaded matcher.
            var batches=new Results?[workers];
            void Search(int part)
            {
                int first=part*files.Length/workers, end=(part+1)*files.Length/workers;
                var result=new Results(Math.Min(capacity,end-first));
                Span<uint> scores=stackalloc uint[Batch];
                for (int start=first;start<end;start+=Batch)
                {
                    token.ThrowIfCancellationRequested();
                    int count=Math.Min(Batch,end-start);
                    if (!engine.Match(rows.AsSpan(start,count),bytes,request,scores)) return;
                    for (int j=0;j<count;j++)
                    {
                        int i=start+j;
                        uint value=scores[j];
                        Match hit;
                        if (rows[i].Length==0)
                        {
                            var file=unicode[i];
                            if (!Passes(file,filters)) continue;
                            hit=words.Length==0 ? new Match(1,filters.Length==0 ? "Recent" : "Filter") :
                                Score(file.Name,words,phrase,file.File.FullPath,file.FolderEnd,file.RootStart);
                            if (hit.Score==0) continue;
                        }
                        else
                        {
                            if (value==0) continue;
                            if ((value&255)>=Reasons.Length || (value>>8) is 0 or >1000) return;
                            hit=new Match((int)(value>>8),Reasons[value&255]);
                        }
                        result.Total++;
                        if (capacity!=0) result.Keep(hit.Reason,new Rank(i,hit.Score,files[i]));
                    }
                }
                batches[part]=result;
            }
            if (workers==1) Search(0);
            else Parallel.For(0,workers,new ParallelOptions {CancellationToken=token,MaxDegreeOfParallelism=workers},Search);
            token.ThrowIfCancellationRequested();
            var final=batches[0];
            if (final==null) return Fallback();
            if (workers>1)
            {
                final=new Results(capacity);
                foreach (var batch in batches)
                {
                    if(batch==null) return Fallback();
                    final.Total+=batch.Total;
                    foreach (var candidate in batch.Best.UnorderedItems)
                        final.Keep(candidate.Element,candidate.Priority);
                    token.ThrowIfCancellationRequested();
                }
            }
            var hits=new FileHit[final.Best.Count];
            while (final.Best.TryDequeue(out var reason,out var rank))
            {
                if ((final.Best.Count&127)==0) token.ThrowIfCancellationRequested();
                hits[final.Best.Count]=new FileHit(rank.File,reason,rank.Score);
            }
            token.ThrowIfCancellationRequested();
            return new(hits,final.Total,null){ Engine=unicode.Count==0?"Rust":"Rust + Unicode" };
        }
    }
}
