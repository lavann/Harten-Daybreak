using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using static Daybreak.TurnSample;

namespace Daybreak;

internal sealed record ChatLine(long Offset,int Length,int Turn,int Rank,bool User,bool Progress,
    DateTimeOffset? Time,string Text,bool Decision);

internal sealed record ChatThread(string Id,string Title,string Project,bool Archived,bool Subagent,
    ChatLine[] Messages);

internal sealed record ChatIndexStatus(int Threads,int Messages,int Pending,int Skipped,long BytesRead,long ElapsedMs);

// Only offsets and structural information go to disk. The text cache belongs
// to the desktop session and can be discarded without losing the bookmarks.
internal sealed class AgentSearchIndex(string home,string? storage)
{
    private const int Magic = 0x31425344;
    private sealed record Book(long Size,long Write,long Created,long Resume,int Turn,ChatLine[] Lines);
    private sealed record Header(string Project,bool Subagent);
    private sealed record Entry(string Path,long Size,long Write,long Created,Header? Header,Book? Book);

    private Dictionary<string,Entry> _entries = new();
    private ChatThread[] _threads = [];
    private ChatIndexStatus _status = new(0,0,0,0,0,0);
    internal ChatThread[] Threads => Volatile.Read(ref _threads);
    internal ChatIndexStatus Status => Volatile.Read(ref _status);

    private string? DirectoryPath => storage == null ? null : Path.Combine(storage,"agent-search");
    private string Marker => Path.Combine(DirectoryPath!,"enabled");
    private static bool Plain(string path) => (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;

    internal bool Enabled
    {
        get
        {
            if (DirectoryPath == null) return _sessionEnabled;
            try
            {
                return File.Exists(Marker) && Plain(DirectoryPath) && Plain(Marker) &&
                    new FileInfo(Marker).Length < 32768 &&
                    string.Equals(File.ReadAllText(Marker),Path.GetFullPath(home),StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (Recoverable(e)) { return false; }
        }
    }
    private bool _sessionEnabled;
    internal bool Temporary => storage == null;

    internal void Configure(bool enable)
    {
        ClearMemory();
        if (DirectoryPath is not { } folder) { _sessionEnabled=enable; return; }
        Directory.CreateDirectory(folder);
        if (!Plain(folder)) throw new IOException("Linked search folder.");
        if (File.Exists(Marker)) File.Delete(Marker);
        Prune([]);
        if (enable)
        {
            using var file=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(Encoding.UTF8.GetBytes(Path.GetFullPath(home)));
        }
    }

    internal void ClearMemory()
    {
        _entries.Clear();
        Volatile.Write(ref _threads,[]);
        Volatile.Write(ref _status,new(0,0,0,0,0,0));
    }

    private void Prune(HashSet<string> keep)
    {
        if (DirectoryPath is not { } folder || !Plain(folder)) return;
        foreach (string file in Directory.EnumerateFiles(folder,"*.idx"))
        {
            string id=Path.GetFileNameWithoutExtension(file);
            if (AgentEntry.ConversationUrl(id)!=null && !keep.Contains(id) && Plain(file)) File.Delete(file);
        }
    }

    internal static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or JsonException or NotSupportedException or System.Security.SecurityException;

    // One serial worker refreshes the inventory. Queries use immutable arrays,
    // including the completed portion of a first build.
    internal void Refresh(CancellationToken cancel)
    {
        if (!Enabled) { ClearMemory(); return; }
        var clock=Stopwatch.StartNew();
        var sources=new AgentPulse(home).SearchSources().OrderByDescending(s=>s.Choice.Updated).ToArray();
        var next=new Dictionary<string,Entry>();
        var threads=new List<ChatThread>();
        int skipped=0, messages=0, processed=0;
        long read=0,last=0;
        void Publish()
        {
            if (!threads.SequenceEqual(Threads)) Volatile.Write(ref _threads,threads.ToArray());
            Volatile.Write(ref _status,new(threads.Count,messages,sources.Length-processed,skipped,read,clock.ElapsedMilliseconds));
        }
        bool cold = _entries.Count == 0;
        if (cold) Publish();
        foreach (var source in sources)
        {
            cancel.ThrowIfCancellationRequested();
            string id=source.Choice.Id;
            try
            {
                var file=new FileInfo(source.File);
                if (!file.Exists || !Plain(source.File)) { skipped++; continue; }
                long size=file.Length, write=file.LastWriteTimeUtc.Ticks, created=file.CreationTimeUtc.Ticks;
                _entries.TryGetValue(id,out var entry);
                if (entry == null || entry.Path!=file.FullName || entry.Size!=size || entry.Write!=write || entry.Created!=created)
                {
                    using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,
                        FileShare.ReadWrite|FileShare.Delete,16384,FileOptions.RandomAccess);
                    var header=ReadHeader(stream,id);
                    Book? book=null;
                    if (header!=null)
                    {
                        var prior=entry?.Created==created && entry.Path==file.FullName ? entry.Book : null;
                        book=Update(stream,id,write,created,header.Subagent,prior,cancel,ref read);
                    }
                    entry=new(file.FullName,size,write,created,header,book);
                }
                next.Add(id,entry);
                if (entry is { Header:{ } meta, Book:{ } index })
                {
                    threads.Add(new(id,source.Choice.Name,meta.Project,source.Archived,meta.Subagent,index.Lines));
                    messages+=index.Lines.Length;
                }
            }
            catch (Exception e) when (Recoverable(e)) { skipped++; }
            finally { processed++; }
            if (cold && clock.ElapsedMilliseconds-last>=350) { Publish(); last=clock.ElapsedMilliseconds; }
        }
        cancel.ThrowIfCancellationRequested();
        if (!Enabled) { ClearMemory(); return; }
        Prune(threads.Select(t=>t.Id).ToHashSet());
        _entries=next;
        Publish();
    }

    private static Header? ReadHeader(FileStream file,string id)
    {
        // Stop at the first newline. Do not parse the rest of a Guardian log.
        using var line=new MemoryStream();
        Span<byte> page=stackalloc byte[4096];
        int n;
        while ((n=file.Read(page))>0 && line.Length < ThreadExport.MaxLine)
        {
            int end=page[..n].IndexOf((byte)'\n');
            line.Write(page[..(end<0?n:end)]);
            if (end<0) continue;
            var data=line.GetBuffer().AsMemory(0,(int)line.Length);
            if (data.Span.StartsWith(new byte[]{239,187,191})) data=data[3..];
            using var doc=JsonDocument.Parse(data);
            var root=doc.RootElement;
            if (Field(root,"type")!="session_meta" || !root.TryGetProperty("payload",out var meta) ||
                !id.Equals(Field(meta,"id"),StringComparison.OrdinalIgnoreCase)) break;
            var kind=SessionMetadata.Classify(data.Span,id,out _);
            if (kind==ThreadKind.Guardian) return null;
            string path=Field(meta,"cwd").TrimEnd('\\','/');
            return new(path[(path.LastIndexOfAny(['\\','/'])+1)..],kind==ThreadKind.Subagent);
        }
        throw new InvalidDataException("Unverified session.");
    }

    private Book Update(FileStream file,string id,long write,long created,bool subagent,Book? prior,CancellationToken cancel,ref long read)
    {
        long limit=file.Length;
        if (prior==null && DirectoryPath is { } folder && Plain(folder))
        {
            try { prior=Restore(file,Path.Combine(folder,id+".idx"),write,created,cancel); }
            catch (Exception e) when (Recoverable(e)) { prior=null; }
        }
        if (prior!=null && (prior.Size>limit || prior.Size==limit && prior.Write!=write ||
            prior.Size<limit && !StillAppended(file,prior))) prior=null;
        if (prior?.Size==limit) return prior;
        var lines=prior?.Lines.ToList() ?? new List<ChatLine>();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        bool publicEvents=subagent || lines.Any(l=>l.Rank>1);
        int turn=prior?.Turn ?? 0;
        file.Position=prior?.Resume ?? 0;
        read+=limit-file.Position;
        void Add(long offset,ReadOnlyMemory<byte> data)
        {
            if (data.Length==0) return;
            // Exclude large command results before walking the JSON tree.
            var head=data.Span[..Math.Min(data.Length,768)];
            // Compaction records can contain a complete earlier transcript.
            // Check the outer type, not tag names embedded in their contents.
            if (head.IndexOf("\"event_msg\""u8)<0 && (publicEvents || head.IndexOf("\"response_item\""u8)<0)) return;
            if (head.IndexOf("\"task_started\""u8)<0 && head.IndexOf("\"turn_started\""u8)<0 &&
                head.IndexOf("\"UserMessage\""u8)<0 && head.IndexOf("\"AgentMessage\""u8)<0 &&
                head.IndexOf("\"user_message\""u8)<0 && head.IndexOf("\"agent_message\""u8)<0 &&
                head.IndexOf("\"message\""u8)<0) return;
            try
            {
                var reader=new Utf8JsonReader(data.Span);
                while(reader.Read())
                {
                    if(reader.CurrentDepth!=1 || reader.TokenType!=JsonTokenType.PropertyName ||
                        !reader.ValueTextEquals("type"u8)) continue;
                    if(!reader.Read() || reader.TokenType!=JsonTokenType.String ||
                        !(reader.ValueTextEquals("event_msg"u8) || !publicEvents && reader.ValueTextEquals("response_item"u8))) return;
                    break;
                }
                using var doc=ParseMessage(data);
                var record=doc.RootElement;
                if (Field(record,"type")=="event_msg" && record.TryGetProperty("payload",out var payload) &&
                    Field(payload,"type") is "turn_started" or "task_started") { turn++; return; }
                var (msg,user,rank)=ThreadExport.Select(record);
                // Subagents can inherit their parent's response items. These
                // are inputs to a model, not a new conversation with the user.
                if (rank==0 || rank==1 && subagent ||
                    rank==3 && Field(msg,"id") is { Length:>0 } uid && !ids.Add(uid)) return;
                if (rank>1) publicEvents=true;
                if (Decode(record,offset,data.Length,turn) is { } item) lines.Add(item);
            }
            catch (JsonException) { }
        }
        long resume=ThreadExport.Scan(file,limit,Add,_=>{},cancel,completeOnly:true);
        if (file.Length<limit) throw new IOException("Session changed.");
        if (lines.Any(l=>l.Rank>1)) lines.RemoveAll(l=>l.Rank==1);
        var ranks=new Dictionary<(int,bool),int>();
        foreach(var item in lines)
        {
            var key=(item.Turn,item.User);
            ranks[key]=Math.Max(item.Rank,ranks.GetValueOrDefault(key));
        }
        lines.RemoveAll(m=>m.Rank!=ranks[(m.Turn,m.User)]);
        var updated=new Book(limit,write,created,resume,turn,lines.ToArray());
        if (DirectoryPath is { } target && Plain(target) && Enabled)
            Save(Path.Combine(target,id+".idx"),updated);
        return updated;
    }

    // A growing file may have been rewritten in place. Revalidate the last
    // indexed message before carrying the previous text into the new snapshot.
    private static bool StillAppended(FileStream file,Book prior)
    {
        if (prior.Lines.Length==0) return true;
        var last=prior.Lines[^1];
        try
        {
            file.Position=last.Offset;
            byte[] record=new byte[last.Length];
            file.ReadExactly(record);
            using var doc=ParseMessage(record);
            return Decode(doc.RootElement,last.Offset,last.Length,last.Turn)==last;
        }
        catch (JsonException) { return false; }
    }

    // JsonDocument rents metadata arrays based on the input size. Strip
    // inline picture payloads first, so a large screenshot doesn't leave
    // megabyte-sized buffers in the shared pool after a search.
    private static JsonDocument ParseMessage(ReadOnlyMemory<byte> data)
    {
        if (data.Length<65536 || data.Span.IndexOf("data:image/"u8)<0) return JsonDocument.Parse(data);
        var reader=new Utf8JsonReader(data.Span);
        ArrayBufferWriter<byte>? compact=null;
        int start=0;
        bool image=false;
        while (reader.Read())
        {
            if (reader.TokenType==JsonTokenType.PropertyName)
                image=reader.ValueTextEquals("image_url"u8) || reader.ValueTextEquals("images"u8);
            if (!image || reader.TokenType!=JsonTokenType.String || !reader.ValueSpan.StartsWith("data:image/"u8)) continue;
            compact??=new();
            compact.Write(data.Span[start..((int)reader.TokenStartIndex+1)]);
            start=(int)reader.BytesConsumed-1;
        }
        if(compact==null) return JsonDocument.Parse(data);
        compact.Write(data.Span[start..]);
        return JsonDocument.Parse(compact.WrittenMemory);
    }

    private static ChatLine? Decode(JsonElement record,long offset,int length,int turn)
    {
        var (message,user,rank)=ThreadExport.Select(record);
        if (rank==0 || ThreadExport.MessageText(message,user,rank) is not { Length:>0 } text) return null;
        DateTimeOffset? time=DateTimeOffset.TryParse(Field(record,"timestamp"),CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,out var stamp) ? stamp.ToUniversalTime() : null;
        return new(offset,length,turn,rank,user,Field(message,"phase")=="commentary",time,text,AgentSearchQuery.IsDecision(text));
    }

    private static void Save(string path,Book book)
    {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var writer=new BinaryWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            {
                writer.Write(Magic);
                writer.Write(book.Size); writer.Write(book.Write); writer.Write(book.Created);
                writer.Write(book.Resume); writer.Write(book.Turn); writer.Write(book.Lines.Length);
                foreach(var line in book.Lines)
                { writer.Write(line.Offset); writer.Write(line.Length); writer.Write(line.Turn); }
            }
            File.Move(tmp,path,true);
        }
        finally { File.Delete(tmp); }
    }

    private static Book? Restore(FileStream session,string path,long write,long created,CancellationToken cancel)
    {
        if (!File.Exists(path) || !Plain(path)) return null;
        using var input=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete));
        if(input.ReadInt32()!=Magic) return null;
        long size=input.ReadInt64(), saved=input.ReadInt64(), origin=input.ReadInt64(), resume=input.ReadInt64();
        int turn=input.ReadInt32(),count=input.ReadInt32();
        if (created!=origin || size>session.Length || size<0 || resume<0 || resume>size || turn<0 ||
            size==session.Length && write!=saved || count<0 || count>1000000 ||
            input.BaseStream.Length-input.BaseStream.Position!=count*16L) return null;
        var items=new ChatLine[count];
        long last=0;
        for (int i=0;i<count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            long offset=input.ReadInt64();
            int length=input.ReadInt32(), seq=input.ReadInt32();
            if (length<=0 || length>ThreadExport.MaxLine || offset<last || offset>resume-length ||
                seq<0 || seq>turn) return null;
            last=offset+length;
            bool pooled=length<=65536;
            byte[] buffer=pooled ? ArrayPool<byte>.Shared.Rent(length) : new byte[length];
            try
            {
                session.Position=offset;
                session.ReadExactly(buffer,0,length);
                using var doc=ParseMessage(buffer.AsMemory(0,length));
                var line=Decode(doc.RootElement,offset,length,seq);
                if(line==null) return null;
                items[i]=line;
            }
            finally { if (pooled) ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
        }
        return new(size,saved,origin,resume,turn,items);
    }
}
