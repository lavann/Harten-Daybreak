using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Daybreak;

// Only a live PermissionRequest can produce a decision. This type is never a
// launch request, an approval policy, a transcript record or an activity feed.
internal sealed record PermissionPrompt(string Provider, string Session, string Tool, string Directory, string Input)
{
    public override string ToString() => "Permission request";
}

internal static class HookProtocol
{
    internal const int MaxBytes = 32 * 1024;
    private const int MaxInput = 4096;
    private static readonly UTF8Encoding Utf8 = new(false,true);
    // Plain text in a WPF control only. Render JSON string values visibly,
    // including shell metacharacters, without displaying Unicode escape aliases.
    private static readonly JsonSerializerOptions Display = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Heuristic privacy boundary. Never redact part of an operation and
    // invite the user to approve the remainder. Defer the whole request.
    private static readonly Regex Sensitive = new(
        @"authorization|bearer\s|(?:access|api|secret|private|account|client)[._ -]?key|token|password|passwd|credential|secret|connectionstring|-----BEGIN |" +
        @"[a-z][a-z0-9+.-]*://[^/\s]*@|[?&](?:sig|key|pwd|auth)=|(?:^|\s)(?:-u|--user|--pass|-p)\s+\S+:\S+|" +
        @"\b(?:pwd|pass|auth|cookie|sas|session[_-]?key|signature)\s*[:=]|--(?:auth|pass|cookie)(?:\s|=)|" +
        @"(?:^|[\\/\s""'])\.(?:env|aws|ssh|netrc|npmrc|pypirc|git-credentials)\b|\bid_(?:rsa|dsa|ecdsa|ed25519)\b|\.(?:pem|pfx|key|p12|kdbx)\b|" +
        @"\b(?:gh[pousr]_|github_pat_|sk-|xox[baprs]-|AKIA)[a-z0-9_-]{8,}|[a-z0-9+/=_-]{36,}|(?:-|/)enc(?:odedcommand)?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static PermissionPrompt? Parse(string provider,string json)
    {
        if (provider is not ("codex" or "claude") || string.IsNullOrWhiteSpace(json) || json.Length>MaxBytes)
            return null;
        try
        {
            if (Utf8.GetByteCount(json)>MaxBytes) return null;
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions { MaxDepth=10 });
            var root=doc.RootElement;
            if (!UniqueObject(root) || Text(root,"hook_event_name")!="PermissionRequest" ||
                Text(root,"session_id") is not { Length:36 } session ||
                !Guid.TryParseExact(session,"D",out var id) || id==Guid.Empty ||
                Text(root,"cwd") is not { } cwd || !LocalPath(cwd) ||
                Text(root,"tool_name") is not { } tool ||
                !root.TryGetProperty("tool_input",out var input) || !UniqueObject(input)) return null;

            // Reject unrecognised scopes, especially subagents which can share
            // their parent's session ID, and non-interactive permission modes.
            foreach (var field in root.EnumerateObject())
            {
                bool supported=field.Name switch
                {
                    "hook_event_name" or "session_id" or "cwd" or "tool_name" or "tool_input" => true,
                    "permission_mode" => field.Value.ValueKind==JsonValueKind.String &&
                        (field.Value.GetString()=="default" ||
                            provider=="claude" && field.Value.GetString() is "acceptEdits" or "manual"),
                    "transcript_path" => field.Value.ValueKind is JsonValueKind.Null or JsonValueKind.String,
                    "turn_id" or "model" => provider=="codex" && field.Value.ValueKind==JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(field.Value.GetString()),
                    // These are options proposed by Claude, never applied or echoed by Daybreak.
                    "permission_suggestions" => provider=="claude" && Suggestions(field.Value),
                    _ => false
                };
                if (!supported) return null;
            }
            if (!Supported(provider,tool,input)) return null;
            var complete=JsonSerializer.Serialize(input,Display);
            if (Utf8.GetByteCount(complete)>MaxInput) return null;
            return new(provider,id.ToString("D"),tool,cwd,complete);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool UniqueObject(JsonElement element)
    {
        if (element.ValueKind!=JsonValueKind.Object) return false;
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in element.EnumerateObject()) if (!keys.Add(field.Name)) return false;
        return true;
    }

    private static string? Text(JsonElement entry,string key) =>
        entry.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString() : null;

    private static bool Suggestions(JsonElement items)
    {
        if (items.ValueKind!=JsonValueKind.Array) return false;
        foreach (var item in items.EnumerateArray())
            if (!UniqueObject(item) || string.IsNullOrWhiteSpace(Text(item,"type"))) return false;
        return true;
    }

    private static bool Visible(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || Sensitive.IsMatch(value)) return false;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value==' ') continue;
            if (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or
                UnicodeCategory.Control or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or
                UnicodeCategory.OtherNotAssigned or UnicodeCategory.EnclosingMark or UnicodeCategory.NonSpacingMark ||
                rune.Value is 0x2800 or 0x3164 or 0xffa0 or 0xfffd) return false;
        }
        return true;
    }

    internal static string SourceLabel(string value) =>
        value is { Length:>0 and <=256 } && Visible(value) ? value : "Selected session";

    private static bool LocalPath(string value) => value.Length is >=3 and <=512 && Visible(value) &&
        WorkspaceTarget.TryCreate(WorkspaceTarget.Folder,value,null,out _,out _);

    private static bool Supported(string provider,string tool,JsonElement input)
    {
        bool claude=provider=="claude";
        bool read=claude && tool=="Read";
        if (read)
        {
            if (Text(input,"file_path") is not { } path || !LocalPath(path) || path[^1] is '\\' or '/') return false;
        }
        else if ((tool!="Bash" && !(claude && tool=="PowerShell")) ||
            Text(input,"command") is not { } command || !Visible(command)) return false;

        foreach (var p in input.EnumerateObject())
        {
            bool valid=p.Name switch
            {
                "file_path" => read,
                "offset" or "limit" => read && p.Value.ValueKind==JsonValueKind.Number &&
                    p.Value.TryGetInt32(out int n) && n>=(p.Name=="offset" ? 0 : 1),
                "command" => !read,
                "description" => !read && (p.Value.ValueKind==JsonValueKind.Null ||
                    p.Value.ValueKind==JsonValueKind.String && Visible(p.Value.GetString()!)),
                "sandbox_permissions" => !claude && p.Value.ValueKind==JsonValueKind.String &&
                    p.Value.GetString()=="require_escalated",
                "timeout" => claude && !read && p.Value.ValueKind==JsonValueKind.Number &&
                    p.Value.TryGetInt32(out int duration) && duration>0,
                "run_in_background" => claude && !read && p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                _ => false
            };
            if (!valid) return false;
        }
        return true;
    }

    // Both providers understand the same minimal, single-call response.
    // No output returns control to the provider's own permission flow.
    internal static string Response(string provider,string decision) =>
        provider is "codex" or "claude" && decision is "allow" or "deny"
            ? JsonSerializer.Serialize(new { hookSpecificOutput=new
                { hookEventName="PermissionRequest", decision=new { behavior=decision } } })
            : "";
}
