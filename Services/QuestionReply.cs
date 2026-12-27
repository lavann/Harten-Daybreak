using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

// Only the explicitly requested question is rehydrated. This object is transient.
internal sealed record ReplyTarget(string ThreadId, string Key, DateTimeOffset At, string CallId,
    int Index, string Title, string[] Options)
{
    internal string? RolloutPath { get; init; }
}

internal static class QuestionReply
{
    private const int MaxTitle = QuestionEvents.MaxTitle, MaxAnswer = 4000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static ReplyTarget? Find(string home, string? folder, AttentionItem item, Profile profile)
    {
        var agent = item.Agent;
        if (profile.PulsePrivate || item.Kind != "Decision" || item.QuestionKey is not string key ||
            agent.QuestionCheckIncomplete || agent.Status != "Waiting" || agent.Updated is not { } at ||
            !agent.CanOpen || !profile.PulseThreads.Contains(agent.Id, StringComparer.OrdinalIgnoreCase)) return null;
        string thread = agent.Id.ToLowerInvariant();
        try
        {
            if (!LocalDirectory(home) || (folder!=null && !LocalDirectory(folder)) ||
                Rollout(home, thread) is not { } file) return null;
            var stored=folder==null ? null : QuestionTracker.Location(folder,thread,key,at);
            if (folder!=null && stored==null) return null;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long end = stream.Length;
            if (end==0) return null;
            stream.Position = end - 1;
            if (stream.ReadByte() != '\n') return null; // A reply might still be appending.

            // Replay any new records since the checkpoint without changing it or
            // hydrating unrelated previews. An answer may have arrived since the click.
            var tracker = new QuestionTracker(folder);
            tracker.Begin([thread], true);
            if (tracker.SaveFailed) return null;
            tracker.Read(thread, stream, end, true, DateTimeOffset.UtcNow);
            // The sign-in shell tracks questions in memory. Rebuild a fresh
            // bounded tail and require the exact original event to be present.
            if ((stored ?? tracker.PendingLocation(thread,key,at)) is not { } marker ||
                marker.Size is <= 0 or > 512 * 1024 || marker.Offset < 0 || marker.Offset >= end - marker.Size)
                return null;
            if (!tracker.CaughtUp(thread) || tracker.SaveFailed ||
                !tracker.Attach(agent with { Id = thread, Questions = [] }).Questions.Any(q => q.Key == key && q.At == at))
                return null;

            stream.Position = Math.Max(0, marker.Offset - 1);
            if (marker.Offset > 0 && stream.ReadByte() != '\n') return null;
            byte[] line = new byte[marker.Size];
            stream.ReadExactly(line);
            if (stream.ReadByte() != '\n' || line.AsSpan().Contains((byte)'\n')) return null;
            var ask = QuestionEvents.Parse(line, false).SingleOrDefault(e => e.Action == QuestionAction.Ask &&
                !e.Synchronous && e.At == at && QuestionTracker.KeyFor(e.CallId, e.Index) == key);
            if (ask == null || ask.RequiresCodex || ask.Text != agent.Summary) return null;

            using var record = JsonDocument.Parse(line);
            string arguments = TurnSample.Field(record.RootElement.GetProperty("payload"), "arguments");
            using var args = JsonDocument.Parse(arguments);
            var question = args.RootElement.GetProperty("questions")[ask.Index];
            if (QuestionEvents.IsSecret(question)) return null;
            string title = TurnSample.Field(question, "title");
            if (!ValidText(title, MaxTitle)) return null;
            string[] options = Options(question);
            file.Refresh();
            if (!file.Exists || file.Length != end || stream.Length != end ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            return new ReplyTarget(thread, key, at, ask.CallId, ask.Index, title, options) { RolloutPath = file.FullName };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
            InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    internal static string Format(ReplyTarget target, string answer)
    {
        if (AgentEntry.ConversationUrl(target.ThreadId) == null || target.At == default ||
            !ValidText(target.Title, MaxTitle) || target.CallId is not { Length: > 0 and <= 256 } ||
            target.CallId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.' or ':')) ||
            target.Index is < 0 or >= 64 || target.Key != QuestionTracker.KeyFor(target.CallId, target.Index))
            throw new ArgumentException("The question no longer matches the reply target.", nameof(target));
        if (!ValidText(answer, MaxAnswer))
            throw new ArgumentException("Enter a reply of up to 4,000 characters.", nameof(answer));

        // Default JSON escaping also protects the surrounding envelope from literal
        // angle brackets in user text. The item ID itself is a nested JSON string.
        string questionItemId = JsonSerializer.Serialize(new object[] { "request_user_input_async", target.CallId, target.Index });
        string body = JsonSerializer.Serialize(new[] { new { questionItemId, question = target.Title, answer } });
        return "<send_user_message_question_reply>\n" + body + "\n</send_user_message_question_reply>";
    }

    private static bool ValidText(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > max || text.Contains('\0')) return false;
        try { StrictUtf8.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    // Options are suggestions. If the complete set cannot be represented safely,
    // leave the custom reply field available without offering partial choices.
    private static string[] Options(JsonElement question)
    {
        if (!question.TryGetProperty("options", out var list) || list.ValueKind != JsonValueKind.Array ||
            list.GetArrayLength() is 0 or > 8) return [];
        var choices = new List<string>();
        foreach (var option in list.EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.String || option.GetString() is not string text ||
                !ValidText(text, 256)) return [];
            choices.Add(text);
        }
        return choices.ToArray();
    }

    private static bool LocalDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return false;
        var chain = new Stack<DirectoryInfo>();
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent) chain.Push(dir);
        return chain.All(dir => dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) == 0);
    }

    private static FileInfo? Rollout(string home, string thread)
    {
        string sessions = Path.Combine(home, "sessions");
        if (!LocalDirectory(sessions)) return null;
        // Match AgentPulse.Discover's depth, exclusions and newest-file rule.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        return new DirectoryInfo(sessions).EnumerateFiles("rollout-*.jsonl", options)
            .Where(file => file.Name.EndsWith(thread + ".jsonl", StringComparison.OrdinalIgnoreCase))
            .MaxBy(file => file.LastWriteTimeUtc);
    }
}
