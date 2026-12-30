using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Daybreak.TurnSample;

namespace Daybreak;

internal sealed record GuardianDecision(DateTimeOffset? Time, string Status, string Action, string Detail,
    string Rationale, string Risk, string Authorization);
internal sealed record GuardianHistory(IReadOnlyList<GuardianDecision> Decisions, string? Notice);

// Review sessions can cover many actions. Inspect a single file on demand, using
// the turn's final assessment, never the conversation embedded in the request.
internal static class GuardianReviews
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxRows = 200;
    private static readonly GuardianHistory Unavailable = new([], "This Guardian session is no longer available locally.");

    internal static GuardianHistory Read(ThreadChoice choice, string? home = null)
    {
        if (choice.Kind != ThreadKind.Guardian || !Guid.TryParseExact(choice.Id, "D", out _)) return Unavailable;
        try
        {
            using var file = new AgentPulse(home).OpenSession(choice.Id);
            if (file == null) return Unavailable;
            long length = file.Length;
            var bytes = new byte[Math.Min(length, MaxBytes)];
            int header = (int)Math.Min(length, SessionMetadata.Limit);
            file.ReadExactly(bytes, 0, header);
            int end = Array.IndexOf(bytes, (byte)'\n', 0, header);
            if (end < 0 || SessionMetadata.Classify(bytes.AsSpan(0, end), choice.Id, out _) != ThreadKind.Guardian)
                return Unavailable;

            bool partial = length > MaxBytes;
            if (partial)
            {
                file.Position = length - MaxBytes;
                file.ReadExactly(bytes);
                end = Array.IndexOf(bytes, (byte)'\n');
                if (end < 0) return new([], "No complete reviews in the most recent 16 MiB.");
            }
            else file.ReadExactly(bytes, header, bytes.Length - header);
            return Parse(bytes, end + 1, partial);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return Unavailable;
        }
    }

    private static GuardianHistory Parse(byte[] bytes, int start, bool partial)
    {
        var rows = new Queue<GuardianDecision>();
        string? turn = null;
        GuardianDecision? current = null;
        bool skipped = false;
        void Finish()
        {
            if (current == null) return;
            if (rows.Count == MaxRows) { rows.Dequeue(); partial = true; }
            rows.Enqueue(current);
            current = null;
            turn = null;
        }

        int end;
        while ((end = Array.IndexOf(bytes, (byte)'\n', start)) >= 0)
        {
            var line = bytes.AsMemory(start, end - start);
            start = end + 1;
            if (line.IsEmpty) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var record = doc.RootElement;
                string kind = Field(record, "type");
                if (kind is not ("event_msg" or "response_item") ||
                    !record.TryGetProperty("payload", out var p)) continue;
                string type = Field(p, "type");
                if (kind == "response_item")
                {
                    if (current != null && type == "message" && Field(p, "role") == "user" &&
                        p.TryGetProperty("internal_chat_message_metadata_passthrough", out var meta) &&
                        Field(meta, "turn_id") == turn && Request(p) is { } request)
                        current = current with { Action = request.Name, Detail = request.Detail };
                    continue;
                }

                string id = Field(p, "turn_id");
                if (id.Length == 0) continue;
                DateTimeOffset? time = record.TryGetProperty("timestamp", out var at) &&
                    at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var t) ? t : null;
                if (type == "task_started")
                {
                    Finish();
                    turn = id;
                    current = new(time, "No decision", "Action unavailable", "", "", "", "");
                }
                else if (current != null && id == turn && type is "task_complete" or "turn_aborted")
                {
                    current = current with { Time = time ?? current.Time };
                    if (type == "turn_aborted") current = current with { Rationale = "The review was interrupted." };
                    else if (p.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                        current = current with { Rationale = "Codex reported a review error." };
                    else current = Assessment(current, Field(p, "last_agent_message"));
                    Finish();
                }
            }
            catch (JsonException) { skipped = true; }
        }
        Finish();
        var newest = rows.ToArray();
        Array.Reverse(newest);
        return new(newest, partial ? "Showing the latest reviews within 16 MiB and 200 entries." :
            skipped || start != bytes.Length ? "Some incomplete or unreadable records were skipped." : null);
    }

    private static GuardianDecision Assessment(GuardianDecision row, string result)
    {
        if (result.Length == 0 || result.Length > 65536) return row;
        try
        {
            using var doc = JsonDocument.Parse(result);
            var decision = doc.RootElement;
            string? status = Field(decision, "outcome") switch { "allow" => "Allowed", "deny" => "Blocked", _ => null };
            if (status == null) return row;
            return row with
            {
                Status = status,
                Rationale = Clean(Field(decision, "rationale"), 1600),
                Risk = Clean(Field(decision, "risk_level"), 24),
                Authorization = Clean(Field(decision, "user_authorization"), 24)
            };
        }
        catch (JsonException) { return row; }
    }

    private static (string Name, string Detail)? Request(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) return null;
        // The action and end marker are separate content parts. Allow up to two
        // trailing metadata parts. Never search transcript text for JSON.
        int n = parts.GetArrayLength();
        string Part(int i) => Field(parts[i], "type") == "input_text" ? Field(parts[i], "text") : "";
        for (int end = n - 1; end >= 2 && end >= n - 3; end--)
        {
            if (Part(end).Trim() != ">>> APPROVAL REQUEST END") continue;
            // Codex splits large action JSON across adjacent text parts. Keep
            // whitespace at chunk boundaries, including inside JSON strings.
            int marker = end - 2;
            while (marker >= 0 && marker >= end - 17 && Part(marker).Trim() != "Planned action JSON:") marker--;
            if (marker < 0 || marker < end - 17) return null;
            var json = new System.Text.StringBuilder();
            for (int i = marker + 1; i < end; i++)
            {
                string part = Part(i);
                if (part.Length == 0 || json.Length + part.Length > 512 * 1024) return null;
                json.Append(part);
            }
            using var doc = JsonDocument.Parse(json.ToString());
            var action = doc.RootElement;
            string tool = Field(action, "tool");
            if (tool is "mcp_tool_call" or "mcp")
            {
                string name = Clean(Field(action, "tool_name"), 120);
                string connector = Clean(Field(action, "connector_name"), 70);
                string title = Clean(Field(action, "tool_title"), 150);
                return (connector.Length == 0 ? "Tool call" : connector, title.Length > 0 && name != title
                    ? $"{title} · {name}" : name);
            }
            if (tool == "request_permissions") return ("Request permissions", Clean(Field(action, "reason"), 480));
            if (tool is "exec_command" or "shell")
                return (CommandName(action), Clean(Field(action, "justification"), 480));
            return ("Tool call", Clean(tool, 120));
        }
        return null;
    }

    // Keep scripts, paths, arguments and environment variables out of the UI.
    private static string CommandName(JsonElement action)
    {
        if (action.TryGetProperty("command", out var args) && args.ValueKind == JsonValueKind.Array && args.GetArrayLength() > 0)
        {
            int length = args.GetArrayLength();
            // Only read the command position. The last argument of an arbitrary
            // executable could be private input.
            var arg = length > 2 && args[length - 2].ValueKind == JsonValueKind.String &&
                args[length - 2].GetString() is "-Command" or "-c" or "-lc" ? args[length - 1] : args[0];
            if (arg.ValueKind == JsonValueKind.String && arg.GetString() is { Length: > 0 and < 4096 } command)
            {
                var verb = Regex.Match(command, @"^\s*([A-Za-z][\w.-]{0,44})(?:\s|$)", RegexOptions.CultureInvariant);
                if (verb.Success) return "Shell command · " + Clean(verb.Groups[1].Value, 45);
            }
        }
        return "Shell command";
    }
}
