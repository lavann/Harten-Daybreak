using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal enum ThreadKind { Conversation, Subagent, Guardian }
internal enum ThreadView { Threads, Sources, Selected, Subagents, Reviews, All }
internal enum ThreadSort { Recent, Oldest, Name }

internal static class ThreadPicker
{
    // Apply the same ordering to the rows and the bulk-select action. Opening
    // the chooser never changes the order of the saved selection.
    internal static List<ThreadChoice> Visible(IEnumerable<ThreadChoice> choices, IReadOnlySet<string> selected,
        ThreadView view, ThreadSort sort, string query)
    {
        string term = query.Trim();
        var matches = choices.Where(c => (view switch
        {
            ThreadView.Selected => selected.Contains(c.Id),
            ThreadView.Sources => c.Id.Contains(':'),
            ThreadView.Subagents => c.Kind == ThreadKind.Subagent,
            ThreadView.Reviews => c.Kind == ThreadKind.Guardian,
            ThreadView.All => true,
            _ => c.Kind == ThreadKind.Conversation && !c.Id.StartsWith("claude:",StringComparison.Ordinal) &&
                !c.Id.StartsWith("vscode:",StringComparison.Ordinal)
        }) && c.Name.Contains(term, StringComparison.OrdinalIgnoreCase));
        var names = StringComparer.CurrentCultureIgnoreCase;
        return (sort switch
        {
            ThreadSort.Name => matches.OrderBy(c => c.Name, names).ThenByDescending(c => c.Updated),
            ThreadSort.Oldest => matches.OrderBy(c => c.Updated == null).ThenBy(c => c.Updated).ThenBy(c => c.Written),
            _ => matches.OrderByDescending(c => c.Updated).ThenByDescending(c => c.Written)
        }).ThenBy(c => c.Name, names).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    internal static string[] SaveOrder(IEnumerable<string> original, IEnumerable<ThreadChoice> available,
        IReadOnlySet<string> selected) =>
        original.Concat(available.Select(c => c.Id)).Where(selected.Contains).Distinct(StringComparer.Ordinal).ToArray();
}

// Invoked only while discovering picker choices. Keep a bounded amount of
// metadata, never parse an unselected session into a Pulse status or preview.
internal static class SessionMetadata
{
    internal const int Limit = 64 * 1024;

    internal static ThreadChoice Describe(Stream file, ThreadChoice choice, byte[] buffer)
    {
        long length = file.Length;
        if (length == 0) return choice;
        int count = (int)Math.Min(length, buffer.Length);
        // Read the header in pages. The first record may contain a long
        // instruction field, which is never copied into the chooser.
        int read = 0, end;
        do
        {
            int page = Math.Min(4096, count - read);
            file.ReadExactly(buffer.AsSpan(read, page));
            end = buffer.AsSpan(read, page).IndexOf((byte)'\n');
            if (end >= 0) end += read;
            read += page;
        }
        while (end < 0 && read < count);

        string? parent = null;
        var kind = end > 0 ? Classify(buffer.AsSpan(0, end), choice.Id, out parent) : ThreadKind.Conversation;
        if (length > count)
        {
            file.Position = length - count;
            file.ReadExactly(buffer, 0, count);
        }
        else if (read < count) file.ReadExactly(buffer, read, count - read);
        var updated = LastEvent(buffer.AsSpan(0, count), length > count);
        return choice with { Kind = kind, Updated = updated ?? choice.Updated,
            ReviewParentId = kind == ThreadKind.Guardian ? parent : null };
    }

    internal static ThreadKind Classify(ReadOnlySpan<byte> line, string id, out string? parent)
    {
        parent = null;
        try
        {
            var reader = new Utf8JsonReader(WithoutBom(line));
            using var doc = JsonDocument.ParseValue(ref reader);
            var record = doc.RootElement;
            if (reader.Read() || TurnSample.Field(record, "type") != "session_meta" ||
                !record.TryGetProperty("payload", out var meta) ||
                !string.Equals(TurnSample.Field(meta, "id"), id, StringComparison.OrdinalIgnoreCase))
                return ThreadKind.Conversation;
            if (Guid.TryParseExact(TurnSample.Field(meta, "parent_thread_id"), "D", out var uuid)) parent = uuid.ToString();
            string kind = TurnSample.Field(meta, "thread_source");
            if (kind == "guardian_review") return ThreadKind.Guardian;
            if (meta.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object &&
                source.TryGetProperty("subagent", out var child) &&
                child.ValueKind is JsonValueKind.Object or JsonValueKind.String)
                return TurnSample.Field(child, "other") == "guardian" ? ThreadKind.Guardian : ThreadKind.Subagent;
            if (kind == "subagent") return ThreadKind.Subagent;
        }
        catch (JsonException) { }
        return ThreadKind.Conversation;
    }

    private static ReadOnlySpan<byte> WithoutBom(ReadOnlySpan<byte> input) =>
        input.StartsWith(System.Text.Encoding.UTF8.Preamble) ? input[3..] : input;

    private static DateTimeOffset? LastEvent(ReadOnlySpan<byte> bytes, bool truncated)
    {
        int end = bytes.LastIndexOf((byte)'\n');
        while (end > 0)
        {
            int start = bytes[..end].LastIndexOf((byte)'\n') + 1;
            if (start == 0 && truncated) break;
            var line = bytes[start..end];
            end = start - 1;
            try
            {
                var json = new Utf8JsonReader(WithoutBom(line));
                if (!json.Read() || json.TokenType != JsonTokenType.StartObject) continue;
                bool activity = false;
                DateTimeOffset? time = null;
                while (json.Read() && json.TokenType == JsonTokenType.PropertyName)
                {
                    bool stamp = json.ValueTextEquals("timestamp"u8);
                    bool type = json.ValueTextEquals("type"u8);
                    if (!json.Read()) break;
                    if (stamp && json.TokenType == JsonTokenType.String && json.TryGetDateTimeOffset(out var at)) time = at;
                    if (type && json.TokenType == JsonTokenType.String)
                        activity = !json.ValueTextEquals("session_meta"u8) && json.ValueSpan.Length != 0;
                    json.Skip();
                }
                if (activity && time.HasValue && json.TokenType == JsonTokenType.EndObject && !json.Read())
                    return time.Value.ToUniversalTime();
            }
            catch (JsonException) { }
        }
        return null;
    }
}
