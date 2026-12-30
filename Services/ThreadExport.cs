using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using static Daybreak.TurnSample;

namespace Daybreak;

internal enum ThreadFormat { Html, Markdown }
internal sealed record ExportSummary(int Messages, int Pictures, int OmittedPictures, int SkippedRecords);
internal sealed class ExportProblem(string message) : IOException(message);

// Index offsets, never transcript bodies. A rollout can be hundreds of MB of
// tool results. The writer seeks back to the visible messages in the snapshot.
internal static class ThreadExport
{
    internal const int MaxLine = 16 * 1024 * 1024;
    private readonly record struct Row(long Offset, int Length, int Turn, bool User, int Rank);
    private static readonly string[] InternalPrefixes = ["# AGENTS.md instructions for ", "<environment_context>",
        "<permissions instructions>", "<skills_instructions>", "<app-context>", "<turn_aborted>", "<system-reminder>"];

    internal static string Extension(ThreadFormat format) => format == ThreadFormat.Html ? ".html" : ".md";
    internal static string Suggest(string title, string id, ThreadFormat format)
    {
        var name = new StringBuilder();
        foreach (char c in title)
        {
            if (name.Length >= 94) break;
            if (char.IsControl(c) || char.IsWhiteSpace(c) || "<>:\"/\\|?*".Contains(c))
            {
                if (name.Length > 0 && name[^1] != '-') name.Append('-');
            }
            else name.Append(c);
        }
        if (name.Length > 0 && char.IsHighSurrogate(name[^1])) name.Length--;
        var clean = name.ToString().Trim('-', '.', ' ');
        return $"Codex-{(clean.Length == 0 ? "thread" : clean)}-{id[..8]}{Extension(format)}";
    }

    internal static ExportSummary Save(string id, string title, ThreadFormat format, string destination,
        CancellationToken cancel, IProgress<int>? progress = null, string? home = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (AgentEntry.ConversationUrl(id) == null) throw new ExportProblem("Choose a local Codex thread.");
        id = Guid.Parse(id).ToString("D");
        home ??= AgentPulse.LocalHome;
        string path = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(path),Extension(format),StringComparison.OrdinalIgnoreCase) ||
            !Path.IsPathFullyQualified(destination) || path.StartsWith(@"\\",StringComparison.Ordinal) ||
            path.AsSpan(2).Contains(':') || !FileBrowser.Local(new DriveInfo(path).DriveType))
            throw new ExportProblem($"Choose a local {Extension(format)} file.");
        var folder = new DirectoryInfo(Path.GetDirectoryName(path)!);
        for (DirectoryInfo? part = folder; part != null; part = part.Parent)
            if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0 ||
                part.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)),StringComparison.OrdinalIgnoreCase))
                throw new ExportProblem("Choose an existing local folder outside Codex storage and linked folders.");
        if (File.Exists(path) || Directory.Exists(path))
            throw new ExportProblem("That name is already in use. Choose a new file name.");

        using var session = new AgentPulse(home).OpenSession(id) ??
            throw new ExportProblem("This thread is no longer available in local Codex sessions.");
        string temp = Path.Combine(folder.FullName, $".daybreak-{Guid.NewGuid():N}.tmp");
        bool pending = false;
        try
        {
            ExportSummary result;
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                pending = true;
                using var writer = new StreamWriter(file, new UTF8Encoding(false), 32768);
                result = Write(session,id,title,format,writer,cancel,progress);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp,path,overwrite:false);
            pending = false;
            return result;
        }
        finally
        {
            if (pending) File.Delete(temp);
        }
    }

    internal static ExportSummary Write(Stream input, string id, string title, ThreadFormat format,
        TextWriter output, CancellationToken cancel, IProgress<int>? progress = null)
    {
        long length = input.Length;
        var rows = new List<Row>();
        var best = new Dictionary<(int,bool),int>();
        var turns = new Dictionary<string,int>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int current = 0, skipped = 0, last = -1;
        bool verified = false;
        var at = DateTimeOffset.UtcNow;
        void Report(int value)
        {
            if (last != value) progress?.Report(last = value);
        }
        int Turn(string key) => key.Length == 0 ? Math.Max(current,1) :
            turns.TryGetValue(key,out int n) ? n : turns[key] = turns.Count+1;

        void Index(long offset, ReadOnlyMemory<byte> data)
        {
            cancel.ThrowIfCancellationRequested();
            if (data.Length == 0) { skipped++; return; }
            if (offset == 0 && data.Span.StartsWith(new byte[]{239,187,191})) { offset+=3; data=data[3..]; }
            if (verified && data.Span.IndexOf("\"event_msg\""u8) < 0 &&
                data.Span.IndexOf("\"response_item\""u8) < 0 && data.Span.IndexOf("\"session_meta\""u8) < 0) return;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var record = doc.RootElement;
                string type = Field(record,"type");
                var payload = Get(record,"payload");
                if (!verified || type == "session_meta")
                {
                    if (type != "session_meta" || offset > 3 && !verified ||
                        !string.Equals(Field(payload,"id"),id,StringComparison.OrdinalIgnoreCase))
                        throw new ExportProblem("The session identity does not match this thread.");
                    if (SessionMetadata.Classify(data.Span,id,out _) == ThreadKind.Guardian)
                        throw new ExportProblem("Guardian sessions contain automatic checks. Use Inspect in Choose agents.");
                    verified = true;
                    return;
                }
                string kind = Field(payload,"type");
                string key = Field(payload,"turn_id");
                if (type=="event_msg" && kind is "task_started" or "turn_started")
                {
                    current = key.Length == 0 ? current+1 : Turn(key);
                    return;
                }
                var (message,user,rank) = Select(record);
                if (rank == 0) return;
                if (Field(message,"id") is { Length: > 0 } uid && rank == 3 && !ids.Add(uid)) return;
                int turn = Turn(key);
                best[(turn,user)] = Math.Max(rank,best.GetValueOrDefault((turn,user)));
                rows.Add(new(offset,data.Length,turn,user,rank));
            }
            catch (JsonException) { skipped++; }
        }

        input.Position = 0;
        Scan(input,length,Index,Report,cancel);
        if (!verified) throw new ExportProblem("No matching local Codex session header was found.");
        rows.RemoveAll(r => best[(r.Turn,r.User)] != r.Rank);
        var document = new ThreadDocument(output,format);
        document.Begin(title,id,at);
        for (int i=0;i<rows.Count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            var row=rows[i];
            Report(75+(int)(24L*i/rows.Count));
            var buffer = ArrayPool<byte>.Shared.Rent(row.Length);
            try
            {
                input.Position = row.Offset;
                input.ReadExactly(buffer,0,row.Length);
                using var doc = JsonDocument.Parse(buffer.AsMemory(0,row.Length));
                var record = doc.RootElement;
                var (message,user,rank) = Select(record);
                if (rank != row.Rank || user != row.User) throw new ExportProblem("The session changed. Try exporting again.");
                var images = new List<string>();
                string? body = MessageText(message,user,rank,images);
                if (body == null) { skipped++; continue; }
                if (body.Length == 0 && images.Count == 0) continue;
                DateTimeOffset? stamp = DateTimeOffset.TryParse(Field(record,"timestamp"),CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,out var time) ? time.ToUniversalTime() : null;
                document.Message(row.Turn,stamp,user,Field(message,"phase")=="commentary",body,images);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray:true); }
        }
        if (input.Length < length) throw new ExportProblem("The session was shortened. Try exporting again.");
        var result = document.Finish(skipped);
        Report(100);
        return result;
    }

    // The search index uses the same text allowlist, without decoding image data.
    internal static string? MessageText(JsonElement message,bool user,int rank,List<string>? images=null)
    {
        var text = new StringBuilder();
        if (rank == 2)
        {
            text.Append(Field(message,"message"));
            if (images != null && Get(message,"images") is { ValueKind: JsonValueKind.Array } pictures)
                foreach (var image in pictures.EnumerateArray())
                    if (image.ValueKind == JsonValueKind.String) images.Add(image.GetString()!);
        }
        else if (Get(message,"content") is { ValueKind: JsonValueKind.Array } content)
        {
            foreach (var part in content.EnumerateArray())
            {
                string partType = Field(part,"type");
                if (partType is "Text" or "text" or "input_text" or "output_text")
                {
                    string block = Field(part,"text");
                    if (user && InternalPrefixes.Any(p => block.AsSpan().TrimStart().StartsWith(p, StringComparison.Ordinal))) continue;
                    if (text.Length > 0) text.AppendLine();
                    text.Append(block);
                }
                else if (images != null && partType is "image" or "input_image" or "Image") images.Add(Field(part,"image_url"));
            }
        }
        string body = text.ToString().Trim();
        if (user && InternalPrefixes.Any(p => body.StartsWith(p,StringComparison.Ordinal))) return "";
        if (user && body.StartsWith("<send_user_message_question_reply>",StringComparison.Ordinal))
        {
            body = Answers(body);
            if (body.Length == 0) return null;
        }
        return body;
    }

    private static JsonElement Get(JsonElement obj,string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name,out var v) ? v : default;

    // Prefer visible completed items per speaker and turn. Older Codex builds
    // can mirror a message in several shapes. Never include calls or reasoning.
    internal static (JsonElement Message,bool User,int Rank) Select(JsonElement record)
    {
        string type = Field(record,"type");
        var p = Get(record,"payload");
        string kind = Field(p,"type");
        if (type=="event_msg" && kind=="item_completed")
        {
            var item = Get(p,"item");
            string tag=Field(item,"type");
            if (tag is "UserMessage" or "user_message") return (item,true,3);
            if (tag is "AgentMessage" or "agent_message" && Visible(item)) return (item,false,3);
        }
        if (type=="event_msg" && (kind=="user_message" || kind=="agent_message" && Visible(p)))
            return (p,kind=="user_message",2);
        if (type=="response_item" && kind=="message")
        {
            if (Field(p,"role")=="user") return (p,true,1);
            if (Field(p,"role")=="assistant" && Visible(p)) return (p,false,1);
        }
        return default;
    }

    private static bool Visible(JsonElement message) =>
        Field(message,"phase") is "" or "final_answer" or "commentary" &&
        Field(message,"channel") is "" or "final" or "commentary";

    private static string Answers(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body[(body.IndexOf('>')+1)..body.LastIndexOf('<')]);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return "";
            return string.Join("\n\n", json.RootElement.EnumerateArray().Select(q =>
                $"**Question**\n\n{Field(q,"question")}\n\n**Answer**\n\n{Field(q,"answer")}"));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException) { return ""; }
    }

    internal static long Scan(Stream file, long length, Action<long,ReadOnlyMemory<byte>> index, Action<int> report,
        CancellationToken cancel, bool completeOnly=false)
    {
        byte[] page = ArrayPool<byte>.Shared.Rent(128*1024);
        using var carry = new MemoryStream();
        long offset = file.Position;
        bool oversized = false;
        try
        {
            while (file.Position < length)
            {
                cancel.ThrowIfCancellationRequested();
                int n=file.Read(page,0,(int)Math.Min(length-file.Position,page.Length));
                if (n==0) throw new EndOfStreamException();
                int from=0;
                while (from<n)
                {
                    int end=Array.IndexOf(page,(byte)'\n',from,n-from);
                    int count=(end<0?n:end)-from;
                    if (carry.Length+count>MaxLine) oversized=true;
                    if (end>=0 && !oversized && carry.Length==0)
                        index(offset,page.AsMemory(from,count));
                    else
                    {
                        if (!oversized) carry.Write(page,from,count);
                        if (end<0) break;
                        index(offset,oversized ? default : carry.GetBuffer().AsMemory(0,(int)carry.Length));
                        carry.SetLength(0);
                        oversized=false;
                    }
                    from=end+1;
                    offset=file.Position-n+from;
                }
                report((int)(75d*file.Position/length));
            }
            if (!completeOnly && (oversized || carry.Length>0))
                index(offset,oversized ? default : carry.GetBuffer().AsMemory(0,(int)carry.Length));
            return offset;
        }
        finally { ArrayPool<byte>.Shared.Return(page,clearArray:true); }
    }
}
