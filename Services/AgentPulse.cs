using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Daybreak;

internal sealed record ThreadChoice(string Id, string Name, DateTimeOffset? Updated)
{
    internal ThreadKind Kind { get; init; }
    internal string? ReviewParentId { get; init; }
    internal DateTimeOffset? Written { get; init; } = Updated;

    // Keep a visible prefix in narrow lists. The full picker puts the name
    // first so large groups of duplicates don't look like a numbered queue.
    internal static ThreadChoice[] ForPicker(IEnumerable<ThreadChoice> source, bool suffix = false)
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
            var endings = group.ToLookup(a => a.Id[^Math.Min(6, a.Id.Length)..]);
            foreach (var item in group.OrderBy(a => a.Id, StringComparer.Ordinal))
            {
                var end = item.Id[^Math.Min(6, item.Id.Length)..];
                labels[item.Id] = suffix ? $"{item.Name} · {(endings[end].Count() == 1 ? end : item.Id)}" :
                    $"{++number} · {end} · {item.Name}";
            }
        }
        for (int i = 0; i < choices.Length; i++)
            if (labels.TryGetValue(choices[i].Id, out var label)) choices[i] = choices[i] with { Name = label };
        return choices;
    }
}
internal sealed record AgentEntry(string Id, string Name, string Status, string Summary, DateTimeOffset? Updated)
{
    // Resolve a moving Claude "latest" selection to the observed session only.
    internal string? LiveSession { get; init; }
    internal bool Completed { get; init; }
    internal bool PendingInput { get; init; }
    internal bool QuestionSignal { get; init; }
    internal IReadOnlyList<PendingQuestion> Questions { get; init; } = [];
    internal bool QuestionCheckIncomplete { get; init; }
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
    internal IReadOnlyList<AgentEntry> Recent { get; init; } = [];
}

// This reader observes local Codex rollouts only. It never opens the state database,
// subscribes to a conversation, sends commands or writes into CODEX_HOME.
internal sealed class AgentPulse
{
    private readonly string _home;
    private readonly QuestionTracker _questions;
    private readonly Dictionary<string, Cached> _cache = new();
    private Dictionary<string, Source>? _sources;
    private DateTimeOffset _indexed;
    private int _rediscover;
    private bool _private;
    internal sealed record Source(string File, ThreadChoice Choice, bool Archived=false);
    internal IReadOnlyCollection<Source> SearchSources() => Discover(true, includeArchived:true).Values;
    private sealed record Cached(string Path, long Length, DateTime Written, bool Private, TurnSample Sample);

    internal static string LocalHome => Environment.GetEnvironmentVariable("CODEX_HOME") is { } path &&
        !string.IsNullOrWhiteSpace(path) ? path :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    internal AgentPulse(string? home = null, string? questionFolder = null)
    {
        _questions = new QuestionTracker(questionFolder);
        _home = string.IsNullOrWhiteSpace(home) ? LocalHome : home;
    }

    internal IReadOnlyList<ThreadChoice> Choices() =>
        Discover(true, picker: true).Values.Select(x => x.Choice)
            .OrderByDescending(x => x.Updated).ThenByDescending(x => x.Written).ToArray();

    private static bool LocalFolder(string path) =>
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    private Dictionary<string, Source> Discover(bool names, bool picker = false, bool includeArchived = false)
    {
        var result = new Dictionary<string, Source>();
        string root = Path.Combine(_home, "sessions");
        if (!LocalFolder(_home)) return result;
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
        var buffer = picker ? new byte[SessionMetadata.Limit] : null;
        string[] roots = includeArchived ? [root, Path.Combine(_home,"archived_sessions")] : [root];
        foreach (var location in roots.Where(LocalFolder))
        foreach (var file in new DirectoryInfo(location).EnumerateFiles("rollout-*.jsonl", options))
        {
            var stem = Path.GetFileNameWithoutExtension(file.Name);
            if (stem.Length < 44 || !Guid.TryParseExact(stem[^36..], "D", out var uuid)) continue;
            var id = uuid.ToString();
            var name = titles.GetValueOrDefault(id, "Thread " + id[..8]);
            var choice = new ThreadChoice(id, name, new DateTimeOffset(file.LastWriteTimeUtc));
            if (buffer != null)
            {
                try
                {
                    if ((File.GetAttributes(file.FullName) & FileAttributes.ReparsePoint) != 0) continue;
                    using var stream = OpenShared(file.FullName);
                    choice = SessionMetadata.Describe(stream, choice, buffer);
                    if (choice.Kind == ThreadKind.Guardian)
                    {
                        string parent = titles.GetValueOrDefault(choice.ReviewParentId ?? "", "");
                        if (parent.Length > 0) choice = choice with { Name = $"Guardian review · {parent}" };
                        else if (!titles.ContainsKey(id)) choice = choice with { Name = "Guardian review" };
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { /* Keep the indexed name and modification time if the writer is busy. */ }
            }
            if (!result.TryGetValue(id, out var previous) || previous.Choice.Updated < choice.Updated ||
                (previous.Choice.Updated == choice.Updated && previous.Choice.Written < choice.Written))
                result[id] = new Source(file.FullName, choice, location != root);
        }
        return result;
    }

    // Reviews and exports resolve an ID locally, never a path supplied in a message.
    internal FileStream? OpenSession(string id)
    {
        if (!Discover(false).TryGetValue(id, out var source) ||
            (File.GetAttributes(source.File) & FileAttributes.ReparsePoint) != 0) return null;
        return OpenShared(source.File);
    }

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

    private TurnSample Inspect(Source source, bool privacy, DateTimeOffset now)
    {
        var file = new FileInfo(source.File);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return new();
        var id = source.Choice.Id;
        if (_cache.TryGetValue(id, out var cached) && cached.Path == source.File &&
            cached.Length == file.Length && cached.Written == file.LastWriteTimeUtc && cached.Private == privacy)
        {
            if (_questions.CaughtUp(id)) return cached.Sample;
            using var follow = OpenShared(source.File);
            _questions.Read(id, follow, follow.Length, privacy, now);
            return cached.Sample;
        }

        using var input = OpenShared(source.File);
        var size = input.Length;
        _questions.Read(id, input, size, privacy, now);
        // Large sessions may contain years of tool output. Start at the end and only
        // widen the read for an open turn with no recent visible agent message.
        TurnSample sample;
        int bytes = 64 * 1024;
        while (true)
        {
            int length = (int)Math.Min(size, bytes);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                var chunk = buffer.AsSpan(0, length);
                input.Position = size - length;
                input.ReadExactly(chunk);
                sample = TurnSample.Parse(chunk, length < size, privacy);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
            if (sample.Sufficient || length == size || bytes >= 1024 * 1024) break;
            bytes *= 4;
        }
        _cache[id] = new Cached(source.File, size, file.LastWriteTimeUtc, privacy, sample);
        return sample;
    }

    internal void Invalidate() => System.Threading.Interlocked.Exchange(ref _rediscover,1);

    // Called serially by refresh requests on a worker thread.
    internal PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
    {
        _questions.Begin(selected, privacy);
        if (System.Threading.Interlocked.Exchange(ref _rediscover,0)!=0 || _private != privacy)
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
                try { row = Inspect(source, privacy, now).Entry(id, source.Choice.Name, now); }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    row = new(id, source.Choice.Name, "Unknown", "Session file is unavailable.", null);
                }
            }
            agents.Add(_questions.Attach(privacy ? row with { Name = "", Summary = "" } : row));
        }
        _questions.Flush();
        if (_questions.SaveFailed)
            for (int i = 0; i < agents.Count; i++)
                agents[i] = agents[i] with { QuestionCheckIncomplete = true };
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
    private bool _boundary, _lastReport, _sameTurn, _completed, _private;
    private bool _questionSignal;
    private string _endTurnId = "";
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

    // An empty preview or a redaction placeholder contains no visible report.
    internal static bool HasReport(string clean)
    {
        foreach (var character in clean.EnumerateRunes())
            if (Rune.IsLetterOrDigit(character) || Rune.IsSymbol(character)) return true;
        return false;
    }

    internal static TurnSample Parse(ReadOnlySpan<byte> bytes, bool truncated, bool privacy)
    {
        var sample = new TurnSample { _private = privacy };
        string? delivered = null;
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
                string kind = Field(record, "type");
                var payload = Child(record, "payload");
                // A successful hand-off to the question UI is not a user's answer.
                // Only accept this exact acknowledgement beside its matching call.
                if (delivered != null)
                {
                    if (kind == "response_item" && Field(payload, "type") is "function_call" or "custom_tool_call" &&
                        Field(payload, "call_id") == delivered && Field(payload, "namespace") is "" or "functions" &&
                        Field(payload, "name") is "functions.request_user_input_async" or "request_user_input_async" &&
                        IsOpenRequest(payload) && at <= sample._updated)
                    {
                        sample._status = "Waiting";
                        sample._questionSignal = true;
                        sample._summary = "";
                    }
                    delivered = null;
                }
                else if (sample._updated == null && kind == "response_item" &&
                    Field(payload, "type") is "function_call_output" or "custom_tool_call_output" &&
                    Field(payload, "call_id") is { Length: > 0 and <= 160 } id &&
                    Child(payload, "output") is { ValueKind: JsonValueKind.String } ack &&
                    (ack.ValueEquals("{\"accepted\":true}") || ack.ValueEquals("{\"accepted\": true}")))
                    delivered = id;
                sample.Observe(kind, payload, at, privacy);
                if (sample.Sufficient && delivered == null) break;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { }
        }
        sample._endTurnId = "";
        return sample;
    }

    private void Observe(string kind, JsonElement p, DateTimeOffset at, bool privacy)
    {
        // Read newest first. Never use prompts, reasoning, tool arguments or output
        // as display text. Sleep durations and delivery receipts are status signals.
        string type = Field(p, "type");
        if (_lastReport)
        {
            FindReport(kind, type, p, at);
            return;
        }
        if (kind == "turn_context")
        {
            // A fresh context without a following activity record must not
            // resurrect an unanswered question from a different turn.
            _boundary = true;
            return;
        }
        if (kind == "event_msg")
        {
            if (type is "task_complete" or "turn_complete" or "turn_aborted" or "task_aborted" or "task_failed" or "turn_failed")
            {
                _boundary = true;
                if (_updated != null) return;
                bool failed = type is "task_failed" or "turn_failed" || Field(p, "status") is "failed" or "error" ||
                    Child(p, "success").ValueKind == JsonValueKind.False ||
                    Child(p, "error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                bool aborted = type is "turn_aborted" or "task_aborted" ||
                    Field(p, "status") is "aborted" or "interrupted" or "cancelled" or "canceled";
                _status = failed ? "Error" : "Idle";
                _updated = at;
                string text = aborted ? "Turn interrupted." : Clean(Field(p, "last_agent_message"), 240);
                if (!privacy) _summary = text;
                if (failed || aborted || Field(p, "phase") is not ("" or "final_answer") ||
                    Field(p, "status") is not ("" or "success" or "completed" or "succeeded")) return;
                _completed = HasReport(text);
                if (text.Length == 0)
                {
                    _lastReport = _sameTurn = true;
                    _endTurnId = Field(p, "turn_id");
                    _boundary = false;
                }
                return;
            }
            if (type is "task_started" or "turn_started" or "user_message")
            {
                _boundary = true;
                Mark(at);
                return;
            }
            if (type is "request_user_input" or "request_user_input_async" or "approval_request" or
                "exec_approval_request" or "apply_patch_approval_request" or "request_permissions")
                Mark(at, IsOpenRequest(p) ? "Waiting" : "Active");
            if (type is "item_completed" or "item_started" or "agent_message" or "exec_command_begin" or
                "exec_command_end" or "patch_apply_begin" or "patch_apply_end" or "approval_response" or
                "exec_approval_response" or "apply_patch_approval_response" or "request_permissions_response" or
                "user_input_response" or "request_user_input_response" or "request_user_input_async_response" or
                "user_input" or "approval_result" or "approval_decision" or "request_user_input_result" or
                "request_user_input_answer" or "exec_approval_decision" or "apply_patch_approval_decision")
            {
                Mark(at);
                if (privacy) { _summary = " "; return; }
                if (type == "agent_message") _summary = Clean(Field(p, "message"), 240);
                var item = Child(p, "item");
                if (type is "item_completed" or "item_started" && Field(item, "type") == "AgentMessage")
                    _summary = Message(item);
            }
            return;
        }
        if (kind != "response_item") return;
        if (type == "message" && Field(p, "role") == "user") Mark(at);
        if (type == "message" && Field(p, "role") == "assistant")
        {
            Mark(at);
            if (privacy) _summary = " ";
            else _summary = Message(p);
        }
        if (type is "function_call" or "custom_tool_call" or "function_call_output" or "custom_tool_call_output")
        {
            if (_updated == null && type is "function_call" or "custom_tool_call")
            {
                if (Field(p, "namespace") is "" or "functions" &&
                    Field(p, "name") is "request_user_input" or "request_user_input_async" or
                        "functions.request_user_input" or "functions.request_user_input_async" &&
                    IsOpenRequest(p))
                {
                    _questionSignal = true;
                    Mark(at, "Waiting");
                }
                Mark(at);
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

    private static bool IsOpenRequest(JsonElement item) =>
        Field(item, "status") is "" or "pending" or "waiting" or "requested" or "open" or "in_progress" &&
        Child(item, "answers").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
        Child(item, "answer").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
        Child(item, "response").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
        Child(item, "result").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
        Child(item, "resolved").ValueKind != JsonValueKind.True &&
        Child(item, "approved").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
        Child(item, "decision").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;

    private void FindReport(string kind, string type, JsonElement payload, DateTimeOffset at)
    {
        // Some records carry the final answer immediately before a silent end.
        // A previous turn's report can still be displayed, but never counted.
        string turnId = Field(payload, "turn_id");
        var item = Child(payload, "item");
        if ((_endTurnId != "" && turnId != "" && turnId != _endTurnId) || at > _updated ||
            kind == "turn_context" ||
            (kind == "event_msg" && type is "task_started" or "turn_started" or "user_message" or
                "turn_aborted" or "task_aborted" or "turn_failed" or "task_failed" or "task_complete" or
                "turn_complete" or "exec_command_end" or "approval_request" or "request_user_input" or "request_user_input_async") ||
            (kind == "response_item" && (Field(payload, "role") == "user" ||
                type is "function_call" or "function_call_output" or "custom_tool_call" or "custom_tool_call_output")))
            _sameTurn = false;
        if (_private && !_sameTurn) { _boundary = true; return; }

        string text;
        string phase = Field(payload, "phase");
        if (kind == "event_msg" && type is "task_complete" or "turn_complete")
            text = Clean(Field(payload, "last_agent_message"), 200);
        else if (kind == "response_item" && type == "message" && Field(payload, "role") == "assistant")
            text = Message(payload);
        else if (kind == "event_msg" && type == "item_completed" && Field(item, "type") == "AgentMessage")
        {
            phase = Field(item, "phase");
            text = Message(item);
        }
        else if (kind == "event_msg" && type == "agent_message" && phase == "final_answer")
            text = Clean(Field(payload, "message"), 240);
        else return;

        if (text.Length == 0) return;
        _completed = _sameTurn && phase == "final_answer" && HasReport(text);
        _boundary = true;
        if (!_private)
            _summary = _completed ? text : $"Earlier update ({at.ToLocalTime():g}) · {text}";
    }

    private static string Message(JsonElement item)
    {
        if (Field(item, "phase") is not ("" or "commentary" or "final_answer")) return "";
        var content = Child(item, "content");
        if (content.ValueKind != JsonValueKind.Array) return "";
        foreach (var part in content.EnumerateArray())
        {
            if (Field(part, "type") is not ("output_text" or "text" or "Text")) continue;
            string text = Clean(Field(part, "text"), 240);
            if (text.Length != 0) return text;
        }
        return "";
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
        return new AgentEntry(id, _private ? "" : name, state, _private ? "" : prefix + summary, _updated)
        {
            Completed = state == "Idle" && _completed,
            QuestionSignal = _questionSignal,
            PendingInput = _status == "Waiting" && state is "Waiting" or "Stale"
        };
    }
}
