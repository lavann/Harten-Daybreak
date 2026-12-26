using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal enum QuestionAction { Ask, Answer, Cancel }

internal sealed record QuestionEvent(QuestionAction Action, string CallId, int Index, DateTimeOffset At, string Text)
{
    // An answers-map result is meaningful only for a matching synchronous call.
    internal bool Synchronous { get; init; }
    internal bool RequiresCodex { get; init; }
    internal string? FieldId { get; init; }
}

// Decode one complete rollout record. Correlation, deduplication and ordering
// across records belong to the reader. Only an Ask can carry display text.
internal static class QuestionEvents
{
    private const string AsyncTool = "request_user_input_async", SyncTool = "request_user_input";
    private const string Open = "<send_user_message_question_reply>";
    private const string Close = "</send_user_message_question_reply>";
    private const int MaxLineBytes = 512 * 1024, MaxBodyChars = 128 * 1024, MaxQuestions = 64;
    internal const int MaxTitle = 4096;
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 16 };

    internal static bool IsCandidate(ReadOnlySpan<byte> utf8) =>
        utf8.Length is > 0 and <= MaxLineBytes &&
        (utf8.IndexOf("request_user_input"u8) >= 0 || utf8.IndexOf("function_call_output"u8) >= 0 ||
         utf8.IndexOf("send_user_message_question_reply"u8) >= 0);

    internal static IReadOnlyList<QuestionEvent> Parse(ReadOnlySpan<byte> utf8, bool privacy)
    {
        if (!IsCandidate(utf8)) return [];
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 16 });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (reader.Read() || !Object(root) || !root.TryGetProperty("timestamp", out var stamp) ||
                stamp.ValueKind != JsonValueKind.String || !stamp.TryGetDateTimeOffset(out var at) || at == default ||
                !root.TryGetProperty("payload", out var payload) || !Object(payload)) return [];
            string type = TurnSample.Field(payload, "type");
            if (TurnSample.Field(root, "type") == "event_msg")
                return type == "user_message" ? Replies(TurnSample.Field(payload, "message"), at) : [];
            if (TurnSample.Field(root, "type") != "response_item") return [];
            if (type == "message")
            {
                if (TurnSample.Field(payload, "role") != "user" || !payload.TryGetProperty("content", out var parts) ||
                    parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() != 1 ||
                    !Object(parts[0]) || TurnSample.Field(parts[0], "type") != "input_text") return [];
                return Replies(TurnSample.Field(parts[0], "text"), at);
            }
            string call = TurnSample.Field(payload, "call_id");
            if (!ValidCall(call)) return [];
            return type switch
            {
                "function_call" => Questions(payload, call, at, privacy),
                "function_call_output" => Output(payload, call, at),
                _ => []
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return [];
        }
    }

    private static IReadOnlyList<QuestionEvent> Questions(JsonElement payload, string call,
        DateTimeOffset at, bool privacy)
    {
        string tool = TurnSample.Field(payload, "name") switch
        {
            "functions.request_user_input_async" => AsyncTool,
            "functions.request_user_input" => SyncTool,
            var name => name
        };
        if (tool is not (SyncTool or AsyncTool) ||
            (payload.TryGetProperty("namespace", out var ns) &&
                (ns.ValueKind != JsonValueKind.String || ns.GetString() is not ("" or "functions")))) return [];
        bool sync = tool == SyncTool;
        if (Cancelled(payload)) return [new QuestionEvent(QuestionAction.Cancel, call, -1, at, "") { Synchronous = sync }];
        if (payload.TryGetProperty("status", out var status) &&
            (status.ValueKind != JsonValueKind.String || status.GetString() != "completed")) return [];
        string args = TurnSample.Field(payload, "arguments");
        if (args.Length is 0 or > MaxBodyChars) return [];
        using var doc = JsonDocument.Parse(args, Options);
        if (!Object(doc.RootElement) || !doc.RootElement.TryGetProperty("questions", out var list) ||
            list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is 0 or > MaxQuestions) return [];
        var events = new List<QuestionEvent>();
        for (int i = 0; i < list.GetArrayLength(); i++)
        {
            var question = list[i];
            if (!Object(question)) continue;
            if (!(sync && question.TryGetProperty("question", out var title)) &&
                !question.TryGetProperty("title", out title)) continue;
            if (title.ValueKind != JsonValueKind.String) continue;
            // The full inbox and reply verifier use the same filtered title.
            // Only compact surfaces should shorten it to a status excerpt.
            bool secret = IsSecret(question);
            string raw = privacy || secret ? "" : title.GetString() ?? "";
            string text = TurnSample.Clean(raw, MaxTitle);
            bool requiresCodex = secret || raw.Length > MaxTitle || !TurnSample.HasReport(text) || raw.Contains('\0');
            if (!privacy && requiresCodex) text = "Open Codex to view this question.";
            string field = sync ? TurnSample.Field(question, "id") : "";
            events.Add(new QuestionEvent(QuestionAction.Ask, call, i, at, text)
                { Synchronous = sync, FieldId = ValidField(field) ? field : null, RequiresCodex = requiresCodex });
        }
        return events;
    }

    internal static bool IsSecret(JsonElement question) =>
        (question.TryGetProperty("isSecret", out var secret) && secret.ValueKind != JsonValueKind.False) ||
        (question.TryGetProperty("is_secret", out var hidden) && hidden.ValueKind != JsonValueKind.False);

    internal static bool IsQueuedReply(string content, string call, int index)
    {
        try
        {
            return Replies(content, DateTimeOffset.MinValue).Any(e => e.CallId == call && e.Index == index);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static IReadOnlyList<QuestionEvent> Replies(string content, DateTimeOffset at)
    {
        if (content.Length > MaxBodyChars) return [];
        string envelope = content.Trim();
        if (!envelope.StartsWith(Open, StringComparison.Ordinal) ||
            !envelope.EndsWith(Close, StringComparison.Ordinal)) return [];
        using var doc = JsonDocument.Parse(envelope.AsMemory(Open.Length, envelope.Length - Open.Length - Close.Length), Options);
        var list = doc.RootElement;
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is 0 or > MaxQuestions) return [];
        var events = new List<QuestionEvent>();
        var seen = new HashSet<(string, int)>();
        foreach (var reply in list.EnumerateArray())
        {
            if (!Object(reply)) continue;
            string key = TurnSample.Field(reply, "questionItemId");
            if (key.Length is 0 or > 512) continue;
            using var parsed = JsonDocument.Parse(key, Options);
            var tuple = parsed.RootElement;
            if (tuple.ValueKind != JsonValueKind.Array || tuple.GetArrayLength() != 3 ||
                tuple[0].ValueKind != JsonValueKind.String || tuple[0].GetString() != AsyncTool ||
                tuple[1].ValueKind != JsonValueKind.String || tuple[1].GetString() is not { } call || !ValidCall(call) ||
                tuple[2].ValueKind != JsonValueKind.Number || !tuple[2].TryGetInt32(out int index) ||
                index is < 0 or >= MaxQuestions) continue;
            bool cancel = Cancelled(reply);
            if (!cancel && string.IsNullOrWhiteSpace(TurnSample.Field(reply, "answer"))) continue;
            if (!seen.Add((call, index))) return []; // Conflicting replies must not settle a question.
            events.Add(new(cancel ? QuestionAction.Cancel : QuestionAction.Answer, call, index, at, ""));
        }
        return events;
    }

    private static IReadOnlyList<QuestionEvent> Output(JsonElement payload, string call, DateTimeOffset at)
    {
        if (Cancelled(payload)) return [new(QuestionAction.Cancel, call, -1, at, "")];
        if (!payload.TryGetProperty("output", out var output)) return [];
        if (output.ValueKind == JsonValueKind.Object) return Outcome(output, call, at);
        if (output.ValueKind != JsonValueKind.String || output.GetString() is not { Length: > 0 and <= MaxBodyChars } text ||
            !text.AsSpan().TrimStart().StartsWith("{")) return [];
        using var doc = JsonDocument.Parse(text, Options);
        return Outcome(doc.RootElement, call, at);
    }

    private static IReadOnlyList<QuestionEvent> Outcome(JsonElement result, string call, DateTimeOffset at)
    {
        if (!Object(result)) return [];
        if (result.TryGetProperty("accepted", out var accepted))
            return accepted.ValueKind == JsonValueKind.False ? [new(QuestionAction.Cancel, call, -1, at, "")] : [];
        if (Cancelled(result)) return [new(QuestionAction.Cancel, call, -1, at, "")];
        if (!result.TryGetProperty("answers", out var answers) || !Object(answers)) return [];
        var events = new List<QuestionEvent>();
        int count = 0;
        foreach (var pair in answers.EnumerateObject())
        {
            if (++count > MaxQuestions) return [];
            if (!ValidField(pair.Name) || !Object(pair.Value) ||
                !pair.Value.TryGetProperty("answers", out var values) || values.ValueKind != JsonValueKind.Array ||
                values.GetArrayLength() is 0 or > MaxQuestions) continue;
            bool answered = false;
            foreach (var value in values.EnumerateArray())
                if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())) answered = true;
            if (answered)
                events.Add(new QuestionEvent(QuestionAction.Answer, call, -1, at, "")
                    { Synchronous = true, FieldId = pair.Name });
        }
        return events;
    }

    private static bool Cancelled(JsonElement item) =>
        TurnSample.Field(item, "status") is "failed" or "declined" or "canceled" or "cancelled" ||
        (item.TryGetProperty("cancelled", out var flag) && flag.ValueKind == JsonValueKind.True) ||
        (item.TryGetProperty("canceled", out flag) && flag.ValueKind == JsonValueKind.True) ||
        (item.TryGetProperty("declined", out flag) && flag.ValueKind == JsonValueKind.True);

    private static bool ValidCall(string id) => id.Length is > 0 and <= 256 &&
        id.AsSpan().IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-.:".AsSpan()) < 0;

    private static bool ValidField(string id) =>
        id.Length is > 0 and <= 128 && !string.IsNullOrWhiteSpace(id) && id.AsSpan().IndexOfAnyInRange('\0', '\u001f') < 0;

    // Reject duplicate keys rather than silently using the last value.
    private static bool Object(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
            if (!keys.Add(field.Name) || keys.Count > 128) return false;
        return true;
    }
}
