using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

// The CLI's exported status list is optional. Discovery never launches a process,
// parses jobs/*/state.json or copies session messages into the activity stream.
internal sealed class ClaudeCodeProvider(string? home = null) : IAgentProvider
{
    internal const string Latest = "latest";
    internal const string Export = "daybreak-agents.json";
    private const string Label = "Claude Code · Latest session";
    private const int Projects = 256, Files = 8192, ChoicesLimit = 512;
    internal static string LocalHome => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } root
        ? root : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    private readonly string _home = home ?? LocalHome;
    private sealed record Signal(string Status, string Text, DateTimeOffset At, bool Completed = false);
    private sealed record Source(string? Path, DateTimeOffset Written, Signal? Exported = null,
        DateTimeOffset LastActivity = default);
    private sealed record Cached(FileItem File, Signal? Signal);
    private readonly Dictionary<string, Cached> _cache = [];
    private readonly Dictionary<string, Signal> _states = [];
    public string Prefix => "claude";

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        NotSupportedException or ArgumentException or InvalidOperationException or JsonException or
        System.Security.SecurityException or InvalidDataException;

    private static string? Id(string value) =>
        value.Length == 36 && Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? id.ToString("D") : null;

    private static string Name(string id) => id == Latest ? Label : "Claude Code · " + id[..8];

    public IReadOnlyList<ThreadChoice> Choices()
    {
        var sources = Discover();
        var choices = sources.OrderByDescending(p => p.Value.Written).Take(ChoicesLimit)
            .Select(p => new ThreadChoice(p.Key, Name(p.Key), p.Value.Written)).ToArray();
        return [new ThreadChoice(Latest, Label, choices.FirstOrDefault()?.Updated), ..choices];
    }

    public PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
    {
        if (selected.Count == 0) return new([], now, null);
        var sources = Discover();
        var recent = sources.Where(x => x.Value.Written - now <= TimeSpan.FromMinutes(2))
            .OrderByDescending(x => x.Value.Written).ThenByDescending(x => x.Value.LastActivity)
            .ThenBy(x => x.Key, StringComparer.Ordinal).FirstOrDefault().Key;
        var rows = new List<AgentEntry>();
        var keep = new HashSet<string>();
        foreach (var key in selected.Distinct().Take(100))
        {
            string? id = key == Latest ? recent : Id(key);
            Source? source = id == null ? null : sources.GetValueOrDefault(id);
            Signal? signal = source?.Exported;
            if (id != null && source?.Path is string path && signal == null)
            {
                keep.Add(id);
                try
                {
                    signal = Inspect(id, path);
                }
                catch (Exception ex) when (Unavailable(ex)) { signal = null; }
            }
            if (signal == null || signal.At - now > TimeSpan.FromMinutes(2))
            {
                string hint = source == null ? "No local session found. Start Claude Code and check its config folder." :
                    "No reliable status in the recent transcript.";
                rows.Add(new(key, privacy ? "" : id == null ? Label : Name(key), "Unknown", privacy ? "" : hint, null));
                continue;
            }
            bool stale = signal.Status is "Active" or "Waiting" && now - signal.At > TimeSpan.FromMinutes(10);
            string title = key == Latest ? $"{Label} · {id![..8]}" : Name(key);
            rows.Add(new AgentEntry(key, privacy ? "" : title, stale ? "Stale" : signal.Status,
                privacy ? "" : stale ? "No recent update. Check Claude Code." : signal.Text, signal.At)
            {
                PendingInput = signal.Status == "Waiting", Completed = signal.Completed,
                LiveSession = !privacy && key==Latest ? id : null
            });
        }
        foreach (var id in _cache.Keys.Where(id => !keep.Contains(id)).ToArray()) _cache.Remove(id);
        return new(rows,now,null);
    }

    private Dictionary<string,Source> Discover()
    {
        var result = new Dictionary<string,Source>();
        try
        {
            string root = FileBrowser.Normalize(_home);
            if (root.Length <= 3 || FileShares.IsMapped(root) || new DriveInfo(root[..3]).DriveType != DriveType.Fixed)
                return result;

            try
            {
                using var pins = new FileOperations.DirectoryPins();
                string projects = Path.Combine(root,"projects");
                pins.Add(projects);
                int remaining = Files;
                foreach (var folder in new DirectoryInfo(projects).EnumerateFileSystemInfos().Take(Projects))
                {
                    if (remaining <= 0) break;
                    if (folder is not DirectoryInfo project || FileInventory.ExcludedAttributes(project.Attributes)) continue;
                    try
                    {
                        using var child = new FileOperations.DirectoryPins();
                        child.Add(FileBrowser.Normalize(project.FullName));
                        // Direct children only. Subagent transcripts live below the session's own directory.
                        foreach (var entry in project.EnumerateFileSystemInfos().Take(remaining))
                        {
                            remaining--;
                            if (entry is not FileInfo file || FileInventory.ExcludedAttributes(file.Attributes) ||
                                !file.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase) ||
                                Id(Path.GetFileNameWithoutExtension(file.Name)) is not string id) continue;
                            if (!result.TryGetValue(id,out var previous) || previous.Written < file.LastWriteTimeUtc)
                                result[id] = new(file.FullName, file.LastWriteTimeUtc);
                        }
                    }
                    catch (Exception ex) when (Unavailable(ex)) { }
                }
            }
            catch (Exception ex) when (Unavailable(ex)) { }
            ReadExport(root,result);
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        return result;
    }

    private void ReadExport(string root, Dictionary<string,Source> sources)
    {
        var fileInfo = FileOperations.Pick(Path.Combine(root,Export));
        DateTimeOffset written = fileInfo.ModifiedUtc;
        var data = FileOperations.ClaudeData(fileInfo,complete:true);
        using var doc = JsonDocument.Parse(TrimBom(data), new JsonDocumentOptions { MaxDepth = 12 });
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() > 512) return;
        var next = new Dictionary<string,Signal>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Id(TurnSample.Field(item,"sessionId")) is not string id ||
                TurnSample.Field(item,"kind") is not ("interactive" or "background")) continue;
            string status = TurnSample.Field(item,"status");
            string waiting = TurnSample.Field(item,"waitingFor") switch
            {
                "permission prompt" => "Approval requested in Claude Code.",
                "sandbox request" => "Sandbox decision needed in Claude Code.",
                _ => "Claude Code needs input."
            };
            Signal? signal = TurnSample.Field(item,"state") switch
            {
                "failed" => new("Error","Claude Code reported a failed task.",written),
                "stopped" => new("Idle","Session stopped.",written),
                "done" => new("Idle","Claude Code reported a completed task.",written,true),
                "blocked" => new("Waiting",waiting,written),
                _ when status == "waiting" => new("Waiting",waiting,written),
                "working" => new("Active","Background task in progress.",written),
                _ when status == "busy" => new("Active","Claude Code is working.",written),
                _ when status == "idle" => new("Idle","Ready for the next prompt.",written),
                _ => null
            };
            if (signal == null) continue;
            // Keep a stable event timestamp across exports of unchanged terminal states.
            if (signal.Status is "Idle" or "Error" && _states.TryGetValue(id,out var previous) &&
                signal with { At = previous.At } == previous && previous.At <= written &&
                !(sources.GetValueOrDefault(id)?.Written > previous.At))
                signal = previous;
            if (!next.TryAdd(id,signal)) return;
        }
        _states.Clear();
        foreach (var (id,signal) in next)
        {
            var file = sources.GetValueOrDefault(id);
            _states[id] = signal;
            if (file != null && file.Written > written) continue;
            sources[id] = new(file?.Path, signal.At, signal, file?.Written ?? DateTimeOffset.MinValue);
        }
    }

    private Signal? Inspect(string id, string path)
    {
        var file = FileOperations.Pick(path);
        if (_cache.TryGetValue(id,out var old) && old.File == file) return old.Signal;
        var bytes = FileOperations.ClaudeData(file,complete:false);
        var signal = LatestSignal(bytes,id,file.Size > bytes.Length);
        _cache[id] = new(file,signal);
        return signal;
    }

    private static ReadOnlyMemory<byte> TrimBom(ReadOnlyMemory<byte> data) =>
        data.Span.StartsWith(Encoding.UTF8.Preamble) ? data[3..] : data;

    // Only inspect structural markers. Never interpret generated text as a
    // permission request, task failure, link, command, or successful completion.
    private static Signal? LatestSignal(byte[] data,string id,bool cut)
    {
        int end = data.Length;
        Signal? ended = null;
        for (int i=0; i<128 && end > 0; i++)
        {
            int start = data.AsSpan(0,end).LastIndexOf((byte)'\n')+1;
            if (start == 0 && cut) break;
            var line = data.AsMemory(start,end-start);
            end = start - 1;
            if (line.Span.Trim((byte)'\r').IsEmpty) continue;
            using var doc = JsonDocument.Parse(TrimBom(line),new JsonDocumentOptions { MaxDepth=32 });
            var evt = doc.RootElement;
            if (evt.ValueKind != JsonValueKind.Object) return null;
            string kind = TurnSample.Field(evt,"type");
            if (kind is not ("user" or "assistant" or "system" or "result")) continue;
            if (kind == "system" && TurnSample.Field(evt,"subtype") != "turn_duration") continue;
            if (evt.TryGetProperty("isSidechain",out var side) && side.ValueKind == JsonValueKind.True) continue;
            if (evt.TryGetProperty("isMeta",out var meta) && meta.ValueKind == JsonValueKind.True) continue;
            string stamp = TurnSample.Field(evt,"timestamp");
            if (Id(TurnSample.Field(evt,"sessionId")) != id ||
                stamp.Length < 17 || !(stamp.EndsWith('Z') || stamp[^6] is '+' or '-' && stamp[^3] == ':') ||
                !evt.TryGetProperty("timestamp",out var time) ||
                !time.TryGetDateTimeOffset(out var at)) return null;
            // A duration can follow either a normal reply or a terminal API error.
            if (kind == "system")
            {
                if (ended != null) return ended;
                ended = new("Idle","Turn ended.",at);
                continue;
            }
            if (kind == "result")
            {
                if (evt.TryGetProperty("is_error",out var error) && error.ValueKind == JsonValueKind.True)
                    return new("Error","Claude Code reported a failed turn.",at);
                return TurnSample.Field(evt,"subtype") == "success" ? new("Idle","Turn completed.",at,true) : null;
            }
            if (kind == "user") return ended ?? new("Active","Recent input or tool result.",at);
            if (evt.TryGetProperty("isApiErrorMessage",out var failed) && failed.ValueKind == JsonValueKind.True)
                return new("Error","Claude Code reported an API error.",at);
            if (!evt.TryGetProperty("message",out var msg) || msg.ValueKind != JsonValueKind.Object) return null;
            string reason = TurnSample.Field(msg,"stop_reason");
            if (reason == "end_turn") return new("Idle","Turn completed.",at,true);
            if (reason == "max_tokens") return new("Idle","Turn reached a token limit.",at);
            if (ended != null) return ended;
            if (msg.TryGetProperty("content",out var parts) && parts.ValueKind == JsonValueKind.Array &&
                parts.EnumerateArray().Any(p => TurnSample.Field(p,"type") == "tool_use" &&
                    TurnSample.Field(p,"name") == "AskUserQuestion"))
                return new("Waiting","Question in Claude Code.",at);
            return new("Active",reason == "tool_use" ? "Tool requested." : "Recent assistant activity.",at);
        }
        return ended;
    }
}

internal static partial class FileOperations
{
    // Verify through the open handle. Allow live appends, refuse links and
    // on-demand placeholders, and never materialise an unbounded transcript.
    internal static byte[] ClaudeData(FileItem item,bool complete)
    {
        if (item.IsFolder || item.Size < 1 || (complete && item.Size > 256 * 1024)) throw new InvalidDataException();
        using var pins = new DirectoryPins();
        pins.Add(Parent(item));
        using var handle = Open(item.Path,ReadData,FileShare.ReadWrite | FileShare.Delete);
        Verify(handle,item);
        byte[] bytes = new byte[(int)Math.Min(item.Size,complete ? 256 * 1024 : 128 * 1024)];
        long offset = item.Size - bytes.Length;
        for (int read=0; read<bytes.Length;)
        {
            int n = RandomAccess.Read(handle,bytes.AsSpan(read),offset+read);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        Verify(handle,item);
        return bytes;
    }
}
