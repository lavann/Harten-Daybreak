using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal interface ICodexRpc
{
    Task<JsonElement> Request(string method, object parameters, CancellationToken stop);
}

internal enum QueueResult { Accepted, AlreadyQueued, NotFound, Changed, Unavailable, Unconfirmed }

// Asynchronous question cards accept a user message in the original thread.
// Never resolve a permission prompt, steer a turn, resume a thread or start work
// on a separate runtime. Only the owning Codex client should run the conversation.
internal static class CodexQueue
{
    internal static async Task<QueueResult> Exchange(ICodexRpc rpc, string home, ReplyTarget target, string? answer,
        Func<Task<ReplyTarget?>> recheck, Action reserve, CancellationToken stop)
    {
        bool attempted = false;
        try
        {
            if (target.RolloutPath == null || AgentEntry.ConversationUrl(target.ThreadId) == null)
                return QueueResult.Changed;
            string? body = answer == null ? null : QuestionReply.Format(target, answer);
            var hello = await rpc.Request("initialize", new
            {
                clientInfo = new { name = "harten_daybreak", title = "Harten Daybreak",
                    version = typeof(CodexQueue).Assembly.GetName().Version!.ToString(3) },
                capabilities = new { experimentalApi = true }
            }, stop);
            if (!SamePath(home, TurnSample.Field(hello, "codexHome"))) return QueueResult.Unavailable;

            string threadId = target.ThreadId;
            var info = await rpc.Request("thread/read", new { threadId, includeTurns = false }, stop);
            var thread = info.GetProperty("thread");
            if (TurnSample.Field(thread, "id") != threadId ||
                !SamePath(target.RolloutPath, TurnSample.Field(thread, "path")) ||
                thread.TryGetProperty("canAcceptDirectInput", out var allowed) && allowed.ValueKind == JsonValueKind.False)
                return QueueResult.Changed;

            // The queue is shared between clients. A repeated client message ID
            // does not itself guarantee deduplication. Check every pending page.
            string? cursor = null;
            for (int page = 0; page < 8; page++)
            {
                var queue = await rpc.Request("thread/queue/list", new { threadId, cursor, limit = 16 }, stop);
                foreach (var submission in queue.GetProperty("data").EnumerateArray())
                    foreach (var input in submission.GetProperty("input").EnumerateArray())
                        if (TurnSample.Field(input, "type") == "text" &&
                            QuestionEvents.IsQueuedReply(TurnSample.Field(input, "text"), target.CallId, target.Index))
                            return QueueResult.AlreadyQueued;
                cursor = queue.GetProperty("nextCursor").GetString();
                if (cursor == null) break;
            }
            if (cursor != null) return QueueResult.Unavailable;
            if (await recheck() is not { } fresh || !SameQuestion(target, fresh)) return QueueResult.Changed;
            if (body == null) return QueueResult.NotFound;
            stop.ThrowIfCancellationRequested();
            string clientUserMessageId = Guid.NewGuid().ToString("D");
            reserve(); // Persist only a question fingerprint before the one permitted write.
            attempted = true;
            var accepted = await rpc.Request("thread/queue/add", new
            {
                threadId, clientUserMessageId,
                input = new[] { new { type = "text", text = body, text_elements = Array.Empty<object>() } }
            }, stop);
            var receipt = accepted.GetProperty("queuedSubmission");
            var parts = receipt.GetProperty("input");
            if (TurnSample.Field(receipt, "clientUserMessageId") != clientUserMessageId ||
                string.IsNullOrWhiteSpace(TurnSample.Field(receipt, "id")) ||
                parts.GetArrayLength() != 1 || TurnSample.Field(parts[0], "type") != "text" ||
                TurnSample.Field(parts[0], "text") != body) return QueueResult.Unconfirmed;
            return QueueResult.Accepted;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The server may have accepted the answer even if we never saw a response.
            return attempted ? QueueResult.Unconfirmed : QueueResult.Unavailable;
        }
    }

    private static bool SameQuestion(ReplyTarget first, ReplyTarget second) =>
        first.ThreadId == second.ThreadId && first.Key == second.Key && first.At == second.At &&
        first.CallId == second.CallId && first.Index == second.Index && first.Title == second.Title &&
        first.Options.SequenceEqual(second.Options) && SamePath(first.RolloutPath!, second.RolloutPath ?? "");

    private static bool SamePath(string expected, string actual)
    {
        if (actual.StartsWith(@"\\?\", StringComparison.Ordinal)) actual = actual[4..];
        return Path.IsPathFullyQualified(actual) &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)).Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual)), StringComparison.OrdinalIgnoreCase);
    }
}
