using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Daybreak;

internal sealed record ThreadChoice(string Id, string Name, DateTimeOffset? Updated)
{
    // The same title can refer to different conversations. Put a short, distinct
    // identifier first so a clipped label still distinguishes the targets.
    internal static ThreadChoice[] ForPicker(IEnumerable<ThreadChoice> source)
    {
        var choices = source.DistinctBy(a => a.Id).Select(a => a with
        {
            Name = string.IsNullOrWhiteSpace(a.Name) ? "Unnamed agent" : a.Name.ReplaceLineEndings(" ").Trim()
        }).ToArray();
        var labels = new Dictionary<string, string>();
        foreach (var group in choices.GroupBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (group.Count() == 1) continue;
            int number = 0;
            foreach (var item in group.OrderBy(a => a.Id, StringComparer.Ordinal))
                labels[item.Id] = $"{++number} · {item.Id[^Math.Min(6, item.Id.Length)..]} · {item.Name}";
        }
        for (int i = 0; i < choices.Length; i++)
            if (labels.TryGetValue(choices[i].Id, out var label)) choices[i] = choices[i] with { Name = label };
        return choices;
    }
}
internal sealed record AgentEntry(string Id, string Name, string Status, string Summary, DateTimeOffset? Updated)
{
    internal bool CanOpen => ConversationUrl(Id) != null;
    // Construct a local conversation URL from a canonical ID. Never use text from
    // an agent, a file path or a display name as a shell target.
    internal static string? ConversationUrl(string? id) =>
        Guid.TryParseExact(id, "D", out var value) && value != Guid.Empty &&
        string.Equals(id, value.ToString("D"), StringComparison.OrdinalIgnoreCase)
            ? $"codex://threads/{value:D}" : null;
}
internal sealed record PulseSnapshot(IReadOnlyList<AgentEntry> Agents, DateTimeOffset Checked, string? Error)
{
    internal string? Scope { get; init; }
}

// This reader observes local Codex rollouts only. It never opens the state database,
// subscribes to a conversation, sends commands or writes into CODEX_HOME.
internal sealed class AgentPulse
{
    private readonly string _home;
    private readonly Dictionary<string, Cached> _cache = new();
    private Dictionary<string, Source>? _sources;
    private DateTimeOffset _indexed;
    private bool _private;
    private sealed record Source(string File, ThreadChoice Choice);
    private sealed record Cached(string Path, long Length, DateTime Written, bool Private, TurnSample Sample);

    internal AgentPulse(string? home = null)
    {
        string? configured = home ?? Environment.GetEnvironmentVariable("CODEX_HOME");
        _home = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
            : configured;
    }

    internal IReadOnlyList<ThreadChoice> Choices() =>
        Discover(true).Values.Select(x => x.Choice).OrderByDescending(x => x.Updated).ToArray();

    private static bool LocalFolder(string path) =>
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    private Dictionary<string, Source> Discover(bool names)
    {
        var result = new Dictionary<string, Source>();
        string root = Path.Combine(_home, "sessions");
        if (!LocalFolder(_home) || !LocalFolder(root)) return result;
        var titles = new Dictionary<string, string>();
        string index = Path.Combine(_home, "session_index.jsonl");
        if (names && File.Exists(index) && (File.GetAttributes(index) & FileAttributes.ReparsePoint) == 0)
        {
            try
            {
                using var input = OpenShared(index);
                using var reader = new StreamReader(input);
                while (reader.ReadLine() is { } line)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var entry = doc.RootElement;
                        if (Guid.TryParseExact(TurnSample.Field(entry, "id"), "D", out var id))
                        {
                            var name = TurnSample.Field(entry, "thread_name");
                            if (!string.IsNullOrWhiteSpace(name))
                                titles[id.ToString()] = TurnSample.Clean(name, 140);
                        }
                    }
                    catch (JsonException) { } // Codex may be appending the final line.
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("rollout-*.jsonl", options))
        {
            var stem = Path.GetFileNameWithoutExtension(file.Name);
            if (stem.Length < 44 || !Guid.TryParseExact(stem[^36..], "D", out var uuid)) continue;
            var id = uuid.ToString();
            var name = titles.GetValueOrDefault(id, "Thread " + id[..8]);
            var updated = new DateTimeOffset(file.LastWriteTimeUtc);
            if (!result.TryGetValue(id, out var previous) || previous.Choice.Updated < updated)
                result[id] = new Source(file.FullName, new ThreadChoice(id, name, updated));
        }
        return result;
    }

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

    private TurnSample Inspect(Source source, bool privacy)
    {
        var file = new FileInfo(source.File);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return new();
        var id = source.Choice.Id;
        if (_cache.TryGetValue(id, out var cached) && cached.Path == source.File &&
            cached.Length == file.Length && cached.Written == file.LastWriteTimeUtc && cached.Private == privacy)
            return cached.Sample;

        using var input = OpenShared(source.File);
        var size = input.Length;
        // Large sessions may contain years of tool output. Start at the end and only
        // widen the read for an open turn with no recent visible agent message.
        TurnSample sample;
        int bytes = 64 * 1024;
        while (true)
        {
            var chunk = new byte[Math.Min(size, bytes)];
            input.Position = size - chunk.Length;
            input.ReadExactly(chunk);
            sample = TurnSample.Parse(chunk, chunk.Length < size, privacy);
            if (sample.Sufficient || chunk.Length == size || bytes >= 1024 * 1024) break;
            bytes *= 4;
        }
        _cache[id] = new Cached(source.File, size, file.LastWriteTimeUtc, privacy, sample);
        return sample;
    }

    // Called serially by the refresh timer on a worker thread.
    internal PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
    {
        if (_private != privacy)
        {
            _sources = null;
            _cache.Clear();
            _private = privacy;
        }
        if (_sources == null || now - _indexed > TimeSpan.FromMinutes(1) || now < _indexed)
        {
            _sources = Discover(!privacy);
            _indexed = now;
        }
        var agents = new List<AgentEntry>();
        foreach (var id in selected.Distinct())
        {
            AgentEntry row;
            if (!_sources.TryGetValue(id, out var source))
                row = new(id, "Thread " + id[..8], "Unknown", "No local session file. Check the selection.", null);
            else
            {
                try { row = Inspect(source, privacy).Entry(id, source.Choice.Name, now); }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    row = new(id, source.Choice.Name, "Unknown", "Session file is unavailable.", null);
                }
            }
            agents.Add(privacy ? row with { Name = "", Summary = "" } : row);
        }
        static int Order(AgentEntry x) => x.Status switch
        {
            "Waiting" => 0, "Error" => 1, "Active" => 2, "Stale" => 3, "Unknown" => 4, _ => 5
        };
        var rows = agents.OrderBy(Order).ThenByDescending(x => x.Updated).ThenBy(x => x.Name).ToArray();
        return new PulseSnapshot(rows, now, _sources.Count == 0 ? "No local Codex sessions found." : null);
    }
}

internal sealed class TurnSample
{
    private string _status = "Unknown", _summary = "";
    private DateTimeOffset? _updated, _sleepUntil;
    private bool _boundary, _lastReport;
    internal bool Sufficient => _boundary || (_updated != null && _summary.Length > 0);

    private static JsonElement Child(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
    internal static string Field(JsonElement obj, string key) =>
        Child(obj, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";

    private static readonly Regex PrivateText = new(
        @"https?://\S+|(?:[a-z]:\\|/(?:home|users|mnt|var|tmp)/)\S+|(?:[a-z0-9_-]{30,})|[\w.+-]+@[\w.-]+\.\w+|\b(?:bearer|password|api[_-]?key|secret|token)[""']?\s*(?:=|:|\s)\s*(?:bearer\s+)?\S+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.NonBacktracking);

    internal static string Clean(string input, int limit)
    {
        var text = input[..Math.Min(4096, input.Length)];
        int fence = text.IndexOf(new string((char)96, 3), StringComparison.Ordinal);
        if (fence >= 0) text = text[..fence];
        int metadata = text.IndexOf("<", StringComparison.Ordinal);
        if (metadata >= 0) text = text[..metadata];
        text = PrivateText.Replace(text, "…").Replace("**", "").Replace("##", "").Replace(((char)96).ToString(), "");
        text = Spaces.Replace(text, " ").Trim();
        if (text.Length <= limit) return text;
        int cut = text.LastIndexOf(' ', limit);
        if (cut < limit * 2 / 3) cut = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..cut].TrimEnd() + "…";
    }

    internal static TurnSample Parse(ReadOnlySpan<byte> bytes, bool truncated, bool privacy)
    {
        var sample = new TurnSample();
        // Ignore an incomplete append and never interpret a cut-off initial line.
        int end = bytes.LastIndexOf((byte)'\n');
        while (end > 0)
        {
            int start = bytes[..end].LastIndexOf((byte)'\n') + 1;
            if (start == 0 && truncated) break;
            var line = bytes[start..end];
            end = start - 1;
            if (line.Length == 0 || line.Length > 512 * 1024) continue;
            try
            {
                var reader = new Utf8JsonReader(line);
                using var doc = JsonDocument.ParseValue(ref reader);
                var record = doc.RootElement;
                if (reader.Read() || Child(record, "timestamp") is not { ValueKind: JsonValueKind.String } stamp ||
                    !stamp.TryGetDateTimeOffset(out var at)) continue;
                sample.Observe(Field(record, "type"), Child(record, "payload"), at, privacy);
                if (sample.Sufficient) break;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { }
        }
        return sample;
    }

    private void Observe(string kind, JsonElement p, DateTimeOffset at, bool privacy)
    {
        // Read newest first. Never use prompts, reasoning, tool arguments or output
        // as display text. Only a scheduled sleep's numeric duration is inspected.
        string type = Field(p, "type");
        if (_lastReport)
        {
            // Some turns end silently. Keep the end time and state of that turn,
            // and explicitly date a previous report instead of implying it is current.
            if (kind == "event_msg" && type is "task_complete" or "turn_complete")
                _summary = Clean(Field(p, "last_agent_message"), 200);
            else if (kind == "response_item" && type == "message" && Field(p, "role") == "assistant")
                Message(p);
            if (_summary.Length > 0)
                _summary = $"Earlier update ({at.ToLocalTime():g}) · {_summary}";
            return;
        }
        if (kind == "event_msg")
        {
            if (type is "task_complete" or "turn_complete" or "turn_aborted" or "task_failed" or "turn_failed")
            {
                _boundary = true;
                if (_updated != null) return;
                _status = type is "task_failed" or "turn_failed" ? "Error" : "Idle";
                _updated = at;
                if (!privacy) _summary = type == "turn_aborted" ? "Turn interrupted." : Clean(Field(p, "last_agent_message"), 240);
                _lastReport = !privacy && _status == "Idle" && _summary.Length == 0;
                _boundary = !_lastReport;
                return;
            }
            if (type is "task_started" or "turn_started" or "user_message")
            {
                _boundary = true;
                Mark(at);
                return;
            }
            if (type is "request_user_input" or "approval_request") Mark(at, "Waiting");
            if (type is "item_completed" or "item_started" or "agent_message" or "exec_command_end")
            {
                Mark(at);
                if (privacy) { _summary = " "; return; }
                if (type == "agent_message") _summary = Clean(Field(p, "message"), 240);
                var item = Child(p, "item");
                if (Field(item, "type") == "AgentMessage") Message(item);
            }
            return;
        }
        if (kind != "response_item") return;
        if (type == "message" && Field(p, "role") == "assistant")
        {
            Mark(at);
            if (privacy) _summary = " ";
            else Message(p);
        }
        if (type is "function_call" or "custom_tool_call" or "function_call_output" or "custom_tool_call_output")
        {
            if (type == "function_call" && _updated == null)
            {
                if (Field(p, "name") == "request_user_input") Mark(at, "Waiting");
                if (Field(p, "name") == "sleep" && Field(p, "namespace") == "clock")
                {
                    using var args = JsonDocument.Parse(Field(p, "arguments"));
                    if (Child(args.RootElement, "duration_ms") is { ValueKind: JsonValueKind.Number } duration &&
                        duration.TryGetInt64(out long ms) && ms is > 0 and <= 43200000)
                        _sleepUntil = at.AddMilliseconds(ms);
                }
            }
            Mark(at);
            if (privacy) _summary = " ";
        }
    }

    private void Message(JsonElement item)
    {
        if (Field(item, "phase") is not ("" or "commentary" or "final_answer")) return;
        var content = Child(item, "content");
        if (content.ValueKind != JsonValueKind.Array) return;
        foreach (var part in content.EnumerateArray())
        {
            if (Field(part, "type") is not ("output_text" or "text" or "Text")) continue;
            _summary = Clean(Field(part, "text"), 240);
            if (_summary.Length != 0) break;
        }
    }

    private void Mark(DateTimeOffset stamp, string status = "Active")
    {
        if (_updated != null) return;
        _updated = stamp;
        _status = status;
    }

    internal AgentEntry Entry(string id, string name, DateTimeOffset now)
    {
        var state = _status;
        string prefix = "";
        if (_updated > now.AddMinutes(2)) state = "Unknown";
        else if (_sleepUntil > now)
            prefix = $"Scheduled pause until {_sleepUntil.Value.ToLocalTime():HH:mm}. ";
        else if (state is "Active" or "Waiting" && now - (_sleepUntil ?? _updated) > TimeSpan.FromMinutes(10))
            state = "Stale";
        string summary = _summary.Length > 0 ? _summary : state switch
        {
            "Idle" => "Turn ended without a final message.",
            "Error" => "Turn failed.",
            "Stale" => "No recent activity in this turn.",
            "Waiting" => "Input was requested.",
            "Active" => "Turn in progress. No update yet.",
            _ => "No readable activity in the local session."
        };
        return new AgentEntry(id, name, state, prefix + summary, _updated);
    }
}
