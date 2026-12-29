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

    // A change rebuilds only the affected blocks. Rows, folder bytes and
    // metadata in every published block remain immutable for concurrent readers.
    private sealed record Block(SearchFile[] Files, NativeRow[] Rows, byte[] Data, Entry[] Unicode);

    private sealed class Packed(NativeFileSearch engine, Block[] blocks)
    {
        private WeakReference<FileMatcher>? _standard;
        private const int Batch = 1024;
        private const int MaxBytes = 96 * 1024 * 1024;
        internal int Count { get; } = blocks.Sum(b => b.Files.Length);
        internal long PayloadBytes { get; } = blocks.Sum(b => b.Data.LongLength + NativeFileSearch.RowBytes * b.Rows.LongLength);
        private readonly bool _mixed = blocks.Any(b => b.Unicode.Length > 0);

        internal int SharedWith(Packed other) => blocks.Select(b => b.Rows).Intersect(other.Blocks.Select(b => b.Rows)).Count();
        private Block[] Blocks => blocks;

        private static readonly string[] Reasons = ["Exact name","Exact stem","Starts with","Word","Contains",
            "Initials","Similar spelling","Letters in order","Recent","Filter","Path","Folder","Phrase",
            "Matched words","Name and folder"];

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private static Block? BuildBlock(NativeFileSearch api, SearchFile[] files, ref byte[] scratch, CancellationToken token)
        {
            var rows = new NativeRow[files.Length];
            // A bounded table of row numbers avoids copying folder strings to
            // a dictionary. A collision only costs another copy of a prefix.
            Span<ushort> slots = stackalloc ushort[Batch];
            slots.Clear();
            List<Entry>? unicode = null;
            int directories = 0, names = 0;
            for (int i = 0; i < files.Length; i++)
            {
                if ((i & 127) == 0) token.ThrowIfCancellationRequested();
                var file = files[i];
                var path = file.FullPath.AsSpan();
                int length = System.IO.Path.GetFileName(path).Length;
                int end = path.Length - length;
                if (length is 0 or > 255 || end > ushort.MaxValue || !Ascii.IsValid(path))
                {
                    unicode ??= [];
                    rows[i].Start = (uint)unicode.Count;
                    unicode.Add(Prepare(file));
                    continue;
                }

                // The same directory can appear under two selected roots.
                // Share its bytes but keep the search scope on the individual row.
                var directory = path[..end];
                int slot = string.GetHashCode(directory, StringComparison.Ordinal) & (Batch - 1);
                int previous = slots[slot] - 1;
                bool first = previous < 0 || rows[previous].Directory != end ||
                    !directory.SequenceEqual(files[previous].FullPath.AsSpan(0, end));
                uint folder;
                if (first)
                {
                    folder = (uint)directories;
                    slots[slot] = (ushort)(i + 1);
                    directories += 8 + end; // character mask and uppercase directory
                }
                else folder = rows[previous].Folder;
                var root = file.Root.AsSpan().TrimEnd('\\');
                int start = root.Length == 2 ? 3 : root.LastIndexOf('\\') + 1;
                rows[i] = new NativeRow
                {
                    Folder = folder, Directory = (ushort)end, Scope = (ushort)Math.Min(start,end),
                    Length = (byte)length, First = first ? (byte)1 : (byte)0
                };
                names += length;
            }
            if (names == 0) return new(files, rows, [], unicode!.ToArray());

            // Scratch is private to one worker and never retained in a
            // published snapshot. Keep only the prefix written by Rust.
            int needed = directories + names * 3;
            if (scratch.Length < needed)
                scratch = new byte[files.Length == Batch ? Math.Max(needed, 80 * 1024) : needed];
            int offset = directories;
            for (int i = 0; i < files.Length; i++)
            {
                if ((i & 127) == 0) token.ThrowIfCancellationRequested();
                ref var row = ref rows[i];
                if (row.Length == 0) continue;
                var path = files[i].FullPath.AsSpan();
                if (row.First != 0 && Ascii.FromUtf16(path[..row.Directory],
                    scratch.AsSpan((int)row.Folder + 8, row.Directory), out _) != OperationStatus.Done) return null;
                row.Start = (uint)offset;
                if (Ascii.FromUtf16(path[row.Directory..], scratch.AsSpan(offset, row.Length), out _) != OperationStatus.Done)
                    return null;
                offset += 3 * row.Length;
            }
            int used = api.Prepare(rows, scratch.AsSpan(0, needed), directories);
            if (used < directories + names || used > needed) return null;
            return new(files, rows, scratch.AsSpan(0, used).ToArray(), unicode?.ToArray() ?? []);
        }

        internal static Packed? Create(NativeFileSearch api, IReadOnlyList<SearchFile> source, CancellationToken token)
        {
            if (source.Count > FileInventory.MaxFiles) return null;
            var input = source as SearchFile[] ?? source.ToArray();
            // Validate the total before starting any parallel allocations.
            long maximum = 0;
            for (int i = 0; i < input.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                maximum += input[i].FullPath.Length + 8L + 2 * Math.Min(255, input[i].FullPath.Length);
                if (maximum > MaxBytes) return null;
            }
            var parts = new Block[(input.Length + Batch - 1) / Batch];
            int workers = Math.Clamp(input.Length / 8000, 1, Math.Min(Environment.ProcessorCount, 8));
            void Build(int worker)
            {
                using var cpuScope = DaybreakCpu.Measure(CpuArea.Index);
                byte[] scratch = [];
                for (int i = worker; i < parts.Length; i += workers)
                {
                    token.ThrowIfCancellationRequested();
                    int start = i * Batch;
                    var files = input.AsSpan(start, Math.Min(Batch, input.Length - start)).ToArray();
                    parts[i] = BuildBlock(api, files, ref scratch, token)!;
                }
            }
            if (workers == 1) Build(0);
            else
                Parallel.For(0, workers, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = workers }, Build);
            token.ThrowIfCancellationRequested();
            if (parts.Any(b => b == null) || parts.Sum(b => (long)b.Data.Length) is 0 or > MaxBytes) return null;
            return new(api, parts);
        }

        internal FileMatcher? Patch(Dictionary<string,SearchFile?> updates, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (updates.Count == 0) return new FileMatcher(this);
            // One edit or a rename is common. Comparing directly avoids hashing
            // every path in the snapshot when there are just one or two keys.
            var small = updates.Count <= 2 && updates.Comparer.Equals(StringComparer.OrdinalIgnoreCase)
                ? updates.Keys.ToArray() : null;
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next = new List<Block>(blocks.Length);
            int count = 0;
            byte[] scratch = [];
            foreach (var block in blocks)
            {
                token.ThrowIfCancellationRequested();
                List<SearchFile>? changed = null;
                bool metadataOnly = true;
                for (int i = 0; i < block.Files.Length; i++)
                {
                    var file = block.Files[i];
                    if ((small != null && !file.FullPath.Equals(small[0], StringComparison.OrdinalIgnoreCase) &&
                        (small.Length == 1 || !file.FullPath.Equals(small[1], StringComparison.OrdinalIgnoreCase))) ||
                        !updates.TryGetValue(file.FullPath, out var replacement))
                    {
                        changed?.Add(file);
                        continue;
                    }
                    if (!found.Add(file.FullPath)) return null;
                    if (changed == null)
                    {
                        changed = new(block.Files.Length);
                        for (int j = 0; j < i; j++) changed.Add(block.Files[j]);
                    }
                    if (replacement == null || replacement.FullPath != file.FullPath || replacement.Root != file.Root)
                        metadataOnly = false;
                    if (replacement != null) changed.Add(replacement);
                }
                if (changed is { Count: 0 }) continue;
                var updated = changed == null ? block : metadataOnly && block.Unicode.Length == 0
                    ? block with { Files = changed.ToArray() }
                    : BuildBlock(engine, changed.ToArray(), ref scratch, token);
                if (updated == null) return null;
                next.Add(updated);
                count += updated.Files.Length;
            }

            var added = new List<SearchFile>();
            foreach (var (path,file) in updates)
            {
                if (found.Contains(path)) continue;
                if (file == null || ++count > FileInventory.MaxFiles) return null;
                added.Add(file);
            }
            if (added.Count != 0 && next.Count != 0 && next[^1].Files.Length < Batch)
            {
                added.InsertRange(0, next[^1].Files);
                next.RemoveAt(next.Count - 1);
            }
            foreach (var group in added.Chunk(Batch))
            {
                var part = BuildBlock(engine, group, ref scratch, token);
                if (part == null) return null;
                next.Add(part);
            }
            if (next.Sum(b => (long)b.Data.Length) > MaxBytes) return null;
            // A long series of deletions should not leave many sparse blocks.
            if (next.Count > 2 * ((count + Batch - 1) / Batch))
                return new FileMatcher(next.SelectMany(b => b.Files).ToArray(), token);
            token.ThrowIfCancellationRequested();
            return new FileMatcher(new Packed(engine, next.ToArray()));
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
                // A Unicode query may need fuzzy matches against ASCII names.
                // Allow collection of the fallback when memory is under pressure.
                var weak = Volatile.Read(ref _standard);
                if (weak == null || !weak.TryGetTarget(out var standard))
                {
                    standard = new FileMatcher(blocks.SelectMany(b => b.Files).ToArray(), token, native: false);
                    Volatile.Write(ref _standard, new WeakReference<FileMatcher>(standard));
                }
                return standard.Find(query,limit,token);
            }
            if (!Ascii.IsValid(query)) return Fallback();
            var request=Encode(filters,words,phrase);
            int capacity=Math.Clamp(limit,0,Count);
            int workers=Math.Clamp(Count/12000,1,Math.Min(Environment.ProcessorCount,8));
            // Bound outstanding work and temporary result storage. Each worker owns
            // its queue, with the same tie-breaker as the single-threaded matcher.
            var batches=new Results?[workers];
            void Search(int part)
            {
                using var cpuScope = DaybreakCpu.Measure(CpuArea.Search);
                int first = part * blocks.Length / workers, end = (part + 1) * blocks.Length / workers;
                var result = new Results(Math.Min(capacity, (end - first) * Batch));
                Span<uint> scores = stackalloc uint[Batch];
                for (int k = first; k < end; k++)
                {
                    token.ThrowIfCancellationRequested();
                    var block = blocks[k];
                    if (block.Data.Length != 0 && !engine.Match(block.Rows, block.Data, request, scores)) return;
                    for (int j = 0; j < block.Files.Length; j++)
                    {
                        Match hit;
                        if (block.Rows[j].Length == 0)
                        {
                            var file = block.Unicode[block.Rows[j].Start];
                            if (!Passes(file,filters)) continue;
                            hit=words.Length==0 ? new Match(1,filters.Length==0 ? "Recent" : "Filter") :
                                Score(file.Name,words,phrase,file.File.FullPath,file.FolderEnd,file.RootStart);
                            if (hit.Score==0) continue;
                        }
                        else
                        {
                            uint value = scores[j];
                            if (value==0) continue;
                            if ((value&255)>=Reasons.Length || (value>>8) is 0 or >1000) return;
                            hit=new Match((int)(value>>8),Reasons[value&255]);
                        }
                        result.Total++;
                        if (capacity!=0) result.Keep(hit.Reason,new Rank(k * Batch + j,hit.Score,block.Files[j]));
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
            return new(hits,final.Total,null){ Engine=_mixed?"Rust + Unicode":"Rust" };
        }
    }
}
