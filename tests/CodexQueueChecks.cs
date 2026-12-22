using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// All RPC traffic ends in FakeRpc. Only the ledger test creates files.
internal static class CodexQueueChecks
{
    private const string Thread = "aaaaaaaa-0000-4000-8000-000000000017";
    private const string Other = "bbbbbbbb-0000-4000-8000-000000000018";
    private const string Call = "call_example";
    private const string Answer = "A fictional reply ✨";

    internal static void Run(string folder, Action<bool, string> expect)
    {
        string home = Path.Combine(folder, "example-home");
        var target = new ReplyTarget(Thread, QuestionTracker.KeyFor(Call, 1),
            new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero), Call, 1,
            "Which build?", ["First", "Second"])
        { RolloutPath = Path.Combine(home, "sessions", $"rollout-{Thread}.jsonl") };

        FakeRpc Client() => new(home, target);
        QueueResult Exchange(FakeRpc rpc, string? answer = Answer, Func<ReplyTarget?>? latest = null,
            Action? reserve = null) => CodexQueue.Exchange(rpc, home, target, answer, () =>
            {
                rpc.Steps.Add("recheck");
                return Task.FromResult<ReplyTarget?>(latest == null ? target : latest());
            }, () =>
            {
                rpc.Steps.Add("reserve");
                reserve?.Invoke();
            }, CancellationToken.None).GetAwaiter().GetResult();

        var client = Client();
        expect(Exchange(client) == QueueResult.Accepted && client.Steps.SequenceEqual(
            ["initialize", "thread/read", "thread/queue/list", "recheck", "reserve", "thread/queue/add"]),
            "verify thread, queue, live question and reservation before a single write");
        var request = client.Writes.Single();
        var input = request.GetProperty("input");
        expect(request.GetProperty("threadId").GetString() == Thread &&
            Guid.TryParseExact(request.GetProperty("clientUserMessageId").GetString(), "D", out _) &&
            input.GetArrayLength() == 1 && input[0].GetProperty("type").GetString() == "text" &&
            input[0].GetProperty("text").GetString() == QuestionReply.Format(target, Answer) &&
            input[0].GetProperty("text_elements").GetArrayLength() == 0,
            "queue exactly the original question binding and the chosen answer");
        expect(client.Reads.All(read => !read.ToString().Contains("fictional reply")) &&
            client.Reads[1].GetProperty("threadId").GetString() == Thread &&
            !client.Reads[1].GetProperty("includeTurns").GetBoolean() &&
            client.Reads[2].GetProperty("threadId").GetString() == Thread,
            "read only the selected thread's metadata and queue without turn history or draft");

        foreach (var (rpc, result) in new[]
        {
            (new FakeRpc(home, target) { Home = folder }, QueueResult.Unavailable),
            (new FakeRpc(home, target) { ThreadId = Other }, QueueResult.Changed),
            (new FakeRpc(home, target) { Path = Path.Combine(home, "different.jsonl") }, QueueResult.Changed),
            (new FakeRpc(home, target) { AllowsInput = false }, QueueResult.Changed)
        })
            expect(Exchange(rpc) == result && !rpc.Steps.Contains("thread/queue/list") && rpc.ReadOnly,
                "reject a different runtime, thread, rollout or input permission before reading the queue");

        var empty = Client();
        expect(Exchange(empty, answer: null) == QueueResult.NotFound && empty.ReadOnly &&
            empty.Steps.Last() == "recheck", "a delivery check never submits a new answer");
        var sibling = target with { Index = 0, Key = QuestionTracker.KeyFor(Call, 0) };
        foreach (string? draft in new[] { Answer, null })
        {
            var duplicate = Client();
            duplicate.Pages.Add(QuestionReply.Format(sibling, "Other question"));
            duplicate.Pages.Add(QuestionReply.Format(target, "An answer from another client"));
            expect(Exchange(duplicate, draft) == QueueResult.AlreadyQueued && duplicate.ReadOnly &&
                duplicate.Cursors.SequenceEqual([null, "page-1"]), "follow pagination and never retry a queued question");
        }
        var otherQuestion = Client();
        otherQuestion.Pages.Add(QuestionReply.Format(sibling, Answer));
        expect(Exchange(otherQuestion) == QueueResult.Accepted && otherQuestion.Writes.Count == 1,
            "identical answer to another question does not suppress this one");
        var paged = Client();
        paged.Pages.AddRange(Enumerable.Repeat("ordinary text", 9));
        expect(Exchange(paged) == QueueResult.Unavailable && paged.Cursors.Count == 8 && paged.ReadOnly,
            "an incomplete queue search blocks submission");

        foreach (var changed in new ReplyTarget?[]
        {
            null, sibling, target with { ThreadId = Other }, target with { At = target.At.AddSeconds(1) },
            target with { Title = "Different" }, target with { Options = ["Updated"] },
            target with { RolloutPath = Path.Combine(home, "replaced.jsonl") }
        })
        {
            var rpc = Client();
            expect(Exchange(rpc, latest: () => changed) == QueueResult.Changed && rpc.ReadOnly,
                "an answered, removed or changed question cannot receive a stale draft");
        }
        var blocked = Client();
        expect(Exchange(blocked, reserve: () => throw new IOException()) == QueueResult.Unavailable &&
            blocked.Writes.Count == 0, "reservation failure prevents queue mutation");
        foreach (string receipt in new[] { "lost", "missing", "wrong-client", "empty-id", "wrong-content", "extra-input" })
        {
            var rpc = Client();
            rpc.Receipt = receipt;
            expect(Exchange(rpc) == QueueResult.Unconfirmed && rpc.Writes.Count == 1 &&
                rpc.Steps.Count(x => x == "reserve") == 1, $"no blind retry after {receipt} receipt");
        }
        CheckLedger(folder, target, expect);
    }

    private static void CheckLedger(string folder, ReplyTarget target, Action<bool, string> expect)
    {
        string root = Path.Combine(folder, "reply-ledger-fixture");
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, ReplyLedger.FileName);
        var item = new AttentionItem(new AgentEntry(Thread, "Example agent", "Waiting", target.Title, target.At),
            "Decision") { QuestionKey = target.Key, CanAnswer = true };
        try
        {
            var ledger = new ReplyLedger(root);
            expect(ledger.Status(item) == ReplyState.None && !File.Exists(file), "delivery starts unreserved");
            ledger.Set(item, ReplyState.Unconfirmed);
            ledger = new ReplyLedger(root);
            expect(ledger.Status(item) == ReplyState.Unconfirmed, "interrupted send remains uncertain across restart");
            expect(ledger.Status(item with { Agent = item.Agent with { Id = Other } }) == ReplyState.None &&
                ledger.Status(item with { Agent = item.Agent with { Updated = target.At.AddMinutes(1) } }) == ReplyState.None &&
                ledger.Status(item with { QuestionKey = QuestionTracker.KeyFor(Call, 0) }) == ReplyState.None,
                "delivery state is specific to thread, question and occurrence");
            ledger.Set(item, ReplyState.Queued);
            ledger = new ReplyLedger(root);
            expect(ledger.Status(item with { Agent = item.Agent with { Name = "", Summary = "" } }) == ReplyState.Queued,
                "a private display can recognize an existing receipt");
            string raw = File.ReadAllText(file);
            using var json = JsonDocument.Parse(raw);
            var only = json.RootElement.EnumerateObject().Single();
            expect(only.Name.Length == 64 && only.Name.All(char.IsAsciiHexDigit) &&
                only.Value.GetInt32() == (int)ReplyState.Queued &&
                !new[] { Thread, Call, target.Key, target.Title, item.Agent.Name, Answer, target.Options[0] }.Any(raw.Contains),
                "ledger stores only a fingerprint and delivery state");
            ledger.Set(item, ReplyState.None);
            expect(new ReplyLedger(root).Status(item) == ReplyState.None, "clear a receipt persistently");
            File.WriteAllText(file, "{");
            var damaged = new ReplyLedger(root);
            bool rejected = false;
            try { damaged.Set(item, ReplyState.Unconfirmed); }
            catch (InvalidDataException) { rejected = true; }
            expect(rejected && damaged.ReadOnly && File.ReadAllText(file) == "{", "damaged ledger prevents blind writes");
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(root);
        }
    }

    private sealed class FakeRpc(string home, ReplyTarget target) : ICodexRpc
    {
        internal string Home = home, ThreadId = target.ThreadId, Path = target.RolloutPath!, Receipt = "valid";
        internal bool AllowsInput = true;
        internal readonly List<string> Steps = [], Pages = [];
        internal readonly List<string?> Cursors = [];
        internal readonly List<JsonElement> Reads = [], Writes = [];
        internal bool ReadOnly => Writes.Count == 0 && !Steps.Contains("reserve");

        public Task<JsonElement> Request(string method, object parameters, CancellationToken stop)
        {
            Steps.Add(method);
            var args = JsonSerializer.SerializeToElement(parameters);
            if (method == "thread/queue/add") Writes.Add(args);
            else Reads.Add(args);
            object result = method switch
            {
                "initialize" => new { codexHome = Home },
                "thread/read" => new { thread = new { id = ThreadId, path = Path, canAcceptDirectInput = AllowsInput } },
                "thread/queue/list" => Page(args),
                "thread/queue/add" => ReceiptFor(args),
                _ => throw new InvalidOperationException("Unexpected RPC method")
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(result));
        }

        private object Page(JsonElement args)
        {
            int index = Cursors.Count;
            Cursors.Add(args.GetProperty("cursor").GetString());
            return new
            {
                data = Pages.Skip(index).Take(1).Select(text => new { input = new[] { new { type = "text", text } } }),
                nextCursor = index + 1 < Pages.Count ? $"page-{index + 1}" : null
            };
        }

        private object ReceiptFor(JsonElement args)
        {
            if (Receipt == "lost") throw new IOException();
            if (Receipt == "missing") return new { };
            var part = args.GetProperty("input")[0];
            return new
            {
                queuedSubmission = new
                {
                    id = Receipt == "empty-id" ? "" : "example-receipt",
                    clientUserMessageId = Receipt == "wrong-client" ? "other" : args.GetProperty("clientUserMessageId").GetString(),
                    input = Receipt switch
                    {
                        "wrong-content" => [JsonSerializer.SerializeToElement(new { type = "text", text = "Different" })],
                        "extra-input" => [part, part],
                        _ => new[] { part }
                    }
                }
            };
        }
    }
}
