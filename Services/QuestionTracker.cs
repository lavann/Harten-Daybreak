using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

internal sealed record PendingQuestion(string Key, DateTimeOffset At, string Text, bool Async = false);

// Activity is a snapshot. Questions form a separate stream of requests and replies.
// The worker advances only through complete JSONL records. A checkpoint carries
// opaque identifiers and offsets so long-running calls can outlive the Pulse tail.
internal sealed class QuestionTracker(string? folder)
{
    internal const string FileName = "questions.json";
    private const int Block = 1024 * 1024, MaxLine = Block / 2, MaxOpen = 512;
    private const string Placeholder = "Unanswered question. Open Codex for details.";
    private sealed record Marker(string Call, int Index, bool Sync, string? Field, DateTimeOffset At,
        long Offset, int Size)
    {
        internal string Key => Call + ":" + Index;
        [JsonIgnore] public string? Text { get; set; }
    }
    private sealed class Cursor
    {
        public long Position { get; set; }
        public string Stamp { get; set; } = "";
        public bool Skipping { get; set; }
        public List<Marker> Pending { get; set; } = [];
        [JsonIgnore] internal long Saved;
        [JsonIgnore] internal bool More, Hydrated;
        [JsonIgnore] internal PendingQuestion[]? Rows;
    }
    private sealed record State(int Version, Dictionary<string, Cursor> Threads);
    private Dictionary<string, Cursor> _threads = new();
    private bool _loaded, _dirty, _readOnly, _privacy, _writeFailed, _full;
    internal bool SaveFailed => _writeFailed || _full;

    internal static string KeyFor(string call, int index) => Hash(call) + ":" + index;

    internal static (long Offset, int Size)? Location(string folder, string thread, string key, DateTimeOffset at)
    {
        var tracker = new QuestionTracker(folder);
        tracker.Load(Path.Combine(folder, FileName));
        return tracker.PendingLocation(thread,key,at);
    }

    internal (long Offset, int Size)? PendingLocation(string thread,string key,DateTimeOffset at)
    {
        if (SaveFailed || !_threads.TryGetValue(thread.ToLowerInvariant(), out var cursor)) return null;
        var marker = cursor.Pending.FirstOrDefault(q => !q.Sync && q.At == at && q.Key == key);
        return marker == null ? null : (marker.Offset, marker.Size);
    }

    internal void Begin(IReadOnlyList<string> selected, bool privacy)
    {
        if (!_loaded)
        {
            _loaded = true;
            if (folder != null) Load(Path.Combine(folder, FileName));
        }
        if (_threads.Count > 0)
        {
            foreach (var id in _threads.Keys.ToArray())
            {
                if (!selected.Contains(id))
                {
                    _threads.Remove(id);
                    _dirty = true;
                }
                else if (_privacy != privacy)
                {
                    var cursor = _threads[id];
                    cursor.Hydrated = false;
                    cursor.Rows = null;
                    foreach (var item in cursor.Pending) item.Text = null;
                }
            }
        }
        _privacy = privacy;
    }

    internal bool CaughtUp(string id) => _threads.TryGetValue(id, out var cursor) && !cursor.More;

    internal AgentEntry Attach(AgentEntry entry)
    {
        if (!_threads.TryGetValue(entry.Id, out var cursor)) return entry;
        if (cursor.Pending.Count == 0 && !cursor.More) return entry;
        var rows = cursor.Rows ??= cursor.Pending.Select(q =>
            new PendingQuestion(q.Key, q.At, _privacy ? "" : q.Text ?? Placeholder, !q.Sync && !_privacy && q.Text != null)).ToArray();
        return entry with { Questions = rows, QuestionCheckIncomplete = cursor.More };
    }

    internal void Read(string id, FileStream stream, long end, bool privacy, DateTimeOffset now)
    {
        if (!_threads.TryGetValue(id, out var c)) _threads[id] = c = new Cursor();
        if (c.Stamp.Length == 0 || c.Position > end || Stamp(stream, c.Position) != c.Stamp)
        {
            // First selection, truncation or replacement. Retain prior open IDs:
            // losing access to the original file is not an answer.
            c.Position = Math.Max(0, end - Block);
            c.Skipping = c.Position > 0 && ByteAt(stream, c.Position - 1) != '\n';
            c.Hydrated = false;
            _dirty = true;
        }
        if (!privacy && !c.Hydrated)
        {
            foreach (var item in c.Pending)
                if (item.Text == null && item.Offset <= end - item.Size)
                    item.Text = Recover(stream, item);
            c.Rows = null;
            c.Hydrated = true;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(Block);
        try
        {
            // Catch up after downtime in bounded passes, even if the file stops changing.
            for (int pass = 0; pass < 4 && c.Position < end; pass++)
            {
                long start = c.Position;
                var block = buffer.AsSpan(0, (int)Math.Min(Block, end - start));
                stream.Position = start;
                stream.ReadExactly(block);
                int consumed = Consume(c, block, start, privacy, now);
                c.Position += consumed;
                if (consumed == 0 || start + block.Length == end) break;
            }
            // A short remainder may be a complete, unread answer after the
            // fourth block. Only an observed EOF can mean a partial final line.
            c.More = c.Position < end && stream.Position < end;
            c.Stamp = Stamp(stream, c.Position);
            if (c.Position - c.Saved >= Block || c.More) _dirty = true;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private int Consume(Cursor c, ReadOnlySpan<byte> bytes, long start, bool privacy, DateTimeOffset now)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            int length = bytes[offset..].IndexOf((byte)'\n');
            if (length < 0)
            {
                if (!c.Skipping && bytes.Length - offset <= MaxLine) return offset;
                c.Skipping = true; // Skip an oversized record through its next newline.
                return bytes.Length;
            }
            if (!c.Skipping && length is > 0 and <= MaxLine)
            {
                var line = bytes.Slice(offset, length);
                if ((c.Pending.Count > 0 || line.IndexOf("request_user_input"u8) >= 0) && QuestionEvents.IsCandidate(line))
                    foreach (var e in QuestionEvents.Parse(line, privacy))
                        if (e.At - now <= TimeSpan.FromMinutes(2)) Apply(c, e, start + offset, length);
            }
            c.Skipping = false;
            offset += length + 1;
        }
        return offset;
    }

    private void Apply(Cursor c, QuestionEvent e, long offset, int length)
    {
        string call = Hash(e.CallId);
        string? field = e.FieldId == null ? null : Hash(e.FieldId);
        if (e.Action == QuestionAction.Ask)
        {
            if (c.Pending.Any(q => q.Call == call && q.Index == e.Index)) return;
            if (_threads.Values.Sum(t => t.Pending.Count) >= MaxOpen)
            {
                _full = true;
                return;
            }
            c.Pending.Add(new Marker(call, e.Index, e.Synchronous, field, e.At, offset, length)
                { Text = _privacy || e.RequiresCodex ? null : e.Text });
        }
        else
        {
            bool Matches(Marker q) => q.Call == call && q.At <= e.At &&
                (e.Action == QuestionAction.Cancel && e.Index == -1 ||
                 q.Sync == e.Synchronous && (e.Index >= 0 ? q.Index == e.Index : field != null && q.Field == field));
            if (c.Pending.RemoveAll(Matches) == 0) return;
        }
        c.Rows = null;
        _dirty = true;
    }

    // Re-read just the original question line on restart. Never trust a saved
    // offset as proof that a record is still the right question.
    private static string? Recover(FileStream stream, Marker marker)
    {
        stream.Position = marker.Offset;
        byte[] bytes = new byte[marker.Size];
        stream.ReadExactly(bytes);
        return QuestionEvents.Parse(bytes, false).FirstOrDefault(e =>
            e.Action == QuestionAction.Ask && !e.RequiresCodex && e.At == marker.At && e.Index == marker.Index &&
            e.Synchronous == marker.Sync && Hash(e.CallId) == marker.Call)?.Text;
    }

    private static int ByteAt(FileStream stream, long position)
    {
        stream.Position = position;
        return stream.ReadByte();
    }

    private static string Stamp(FileStream stream, long position)
    {
        Span<byte> prior = stackalloc byte[(int)Math.Min(128, position)];
        stream.Position = position - prior.Length;
        stream.ReadExactly(prior);
        return Convert.ToHexString(SHA256.HashData(prior));
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or JsonException;

    private void Load(string file)
    {
        if (!File.Exists(file)) return;
        try
        {
            var info = new FileInfo(file);
            if (info.Length > Block || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            var state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(file));
            if (state is not { Version: 1, Threads.Count: <= 100 }) throw new InvalidDataException();
            int count = 0;
            foreach (var (id, c) in state.Threads)
            {
                if (AgentEntry.ConversationUrl(id) == null || c == null || !Digest(c.Stamp) || c.Position < 0 ||
                    c.Pending == null || (count += c.Pending.Count) > MaxOpen ||
                    c.Pending.Any(q => q == null || !Digest(q.Call) || q.Index is < 0 or >= 64 ||
                        (q.Field != null && !Digest(q.Field)) || q.At == default ||
                        q.Offset < 0 || q.Size is <= 0 or > MaxLine) ||
                    c.Pending.DistinctBy(q => q.Key).Count() != c.Pending.Count) throw new InvalidDataException();
                c.Saved = c.Position;
            }
            _threads = state.Threads;
        }
        catch (Exception e) when (Unavailable(e)) { _readOnly = _writeFailed = true; }
    }

    internal void Flush()
    {
        if (!_dirty || folder == null || _readOnly) return;
        try
        {
            Directory.CreateDirectory(folder);
            string temporary = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new State(1, _threads)));
                File.Move(temporary, Path.Combine(folder, FileName), true);
                foreach (var c in _threads.Values) c.Saved = c.Position;
                _dirty = _writeFailed = false;
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception e) when (Unavailable(e)) { _writeFailed = true; }
    }
}
