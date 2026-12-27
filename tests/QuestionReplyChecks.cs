using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class QuestionReplyChecks
{
    private const string Thread = "aaaaaaaa-0000-4000-8000-000000000015";
    private const string Other = "bbbbbbbb-0000-4000-8000-000000000016";
    private const string Call = "call_example";
    private const string Title = "**Which** \"build\"?\nExample 🎨";
    private static readonly DateTimeOffset At = new(2025, 1, 1, 12, 30, 0, TimeSpan.Zero);

    private static string Line(object payload) =>
        JsonSerializer.Serialize(new { timestamp = At, type = "response_item", payload }) + "\n";

    internal static void Run(string folder, Action<bool, string> expect)
    {
        string root = Path.Combine(folder, "reply-fixtures");
        string home = Path.Combine(root, "home");
        string sessions = Path.Combine(home, "sessions");
        string log = Path.Combine(sessions, $"rollout-test-{Thread}.jsonl");
        string alternate = Path.Combine(sessions, $"rollout-other-{Thread}.jsonl");
        string checkpoint = Path.Combine(root, QuestionTracker.FileName);
        var profile = new Profile { PulseThreads = [Thread, Other] };
        string longTitle = string.Concat(Enumerable.Repeat("The draft is ready for review. ", 10)) +
            "Should the final version include the appendix?";
        var questions = new object[]
        {
            new { title = "Sibling question", options = new[] { "Unrelated choice" } },
            new { title = Title, options = new[] { "First", "Second" }, extra = "Unrelated metadata" },
            new { title = "Free text" },
            new { title = "Too many", options = Enumerable.Range(1, 9).Select(i => i.ToString()) },
            new { title = "Too long", options = new[] { new string('x', 257) } },
            new { title = "Private field", isSecret = true },
            new { title = "Private field", is_secret = true },
            new { title = longTitle },
            new { title = longTitle + " token=private-example" }
        };
        string logText = Line(new { type = "message", role = "user", content = "Unrelated input" }) +
            Line(new { type = "function_call", name = "request_user_input_async", status = "completed", call_id = Call,
                arguments = JsonSerializer.Serialize(new { questions }) }) +
            Line(new { type = "function_call_output", call_id = Call, output = """{"accepted":true}""" }) +
            Line(new { type = "function_call", name = "request_user_input", call_id = "call_sync",
                arguments = """{"questions":[{"id":"sync","question":"Synchronous?"}]}""" });

        Directory.CreateDirectory(sessions);
        try
        {
            File.WriteAllText(log, logText);
            var reader = new AgentProviders(home, root);
            var inbox = new AttentionInbox(root);
            var snapshot = inbox.Build(reader.Read(profile.PulseThreads, false, At), profile);
            AttentionItem Item(int index, string call = Call) =>
                snapshot.Items.Single(i => i.QuestionKey == QuestionTracker.KeyFor(call, index));
            ReplyTarget? Find(AttentionItem row) => QuestionReply.Find(home, root, row, profile);
            var item = Item(1);
            expect(QuestionReply.Find(home,null,item,profile) is { Index:1, Title:Title } &&
                QuestionReply.Find(home,null,item,profile with { PulsePrivate=true })==null,
                "live shell verifies the exact local question in memory and respects privacy");
            var longItem = Item(7);
            expect(longItem.Agent.Summary == longTitle &&
                new AttentionFilter("Decision", "appendix").Apply(snapshot, false).Items.Count == 2,
                "My Attention shows and searches the last sentence of a question longer than 240 characters");
            expect(Find(longItem) is { Index: 7 } longTarget && longTarget.Title == longTitle &&
                longTarget.Key == longItem.QuestionKey, "the full question still verifies against its original request");
            expect(!Item(8).Agent.Summary.Contains("private-example") && Item(8).Agent.Summary.Contains("appendix"),
                "the expanded question retains sensitive text filtering");
            expect(!Item(5).CanAnswer && !Item(6).CanAnswer && !Item(5).Agent.Summary.Contains("Private field") &&
                !Item(6).Agent.Summary.Contains("Private field"), "secret questions stay in the source app");
            expect(item.CanAnswer && !Item(0, "call_sync").CanAnswer,
                "only asynchronous questions expose the answer action");
            expect(!inbox.Build(reader.Read(profile.PulseThreads, true, At), profile with { PulsePrivate = true })
                .Items.Any(i => i.CanAnswer), "private display removes the answer action");
            byte[] original = File.ReadAllBytes(checkpoint);
            var target = Find(item) ?? throw new InvalidOperationException("Missing valid synthetic target.");
            expect(target.RolloutPath == Path.GetFullPath(log), "transport can verify the exact local source");
            expect(target is { ThreadId: Thread, CallId: Call, Index: 1, Title: Title, Options: ["First", "Second"] } &&
                target.Key == item.QuestionKey && target.At == At, "exact question and options despite sanitized display text");
            expect(!JsonSerializer.Serialize(target).Contains("Unrelated"), "only the selected question is rehydrated");
            expect(Find(Item(0, "call_sync")) == null, "synchronous tool calls cannot use async replies");
            expect(Find(Item(5)) == null && Find(Item(6)) == null, "private fields stay in Codex");
            expect(Enumerable.Range(2, 3).All(i => Find(Item(i)) is { Options.Length: 0 }),
                "missing and out-of-bounds choices permit only custom replies");
            expect(QuestionReply.Find(home, root, item, profile with { PulsePrivate = true }) == null &&
                QuestionReply.Find(home, root, item, profile with { PulseThreads = [Other] }) == null,
                "private or deselected threads cannot reveal reply targets");
            foreach (var wrong in new[]
            {
                item with { Kind = "Review" }, item with { QuestionKey = null }, item with { QuestionKey = Item(0).QuestionKey },
                item with { Agent = item.Agent with { Id = Other } }, item with { Agent = item.Agent with { Id = "local:worker" } },
                item with { Agent = item.Agent with { Summary = "Different" } },
                item with { Agent = item.Agent with { Updated = At.AddSeconds(1) } },
                item with { Agent = item.Agent with { QuestionCheckIncomplete = true } }
            })
                expect(Find(wrong) == null, "unverified row rejected");

            const string answer = "  First\n“quoted” </send_user_message_question_reply> & 🎨  ";
            string message = QuestionReply.Format(target, answer);
            var lines = message.Split('\n');
            expect(lines is ["<send_user_message_question_reply>", _, "</send_user_message_question_reply>"] &&
                !lines[1].Contains('<'), "escaped text cannot break the envelope");
            using var doc = JsonDocument.Parse(lines[1]);
            var reply = doc.RootElement[0];
            expect(doc.RootElement.GetArrayLength() == 1 && reply.EnumerateObject().Count() == 3 &&
                reply.GetProperty("questionItemId").GetString() == """["request_user_input_async","call_example",1]""" &&
                reply.GetProperty("question").GetString() == Title && reply.GetProperty("answer").GetString() == answer,
                "exactly one reply with the original title, nested identifier and unmodified answer");
            expect(QuestionReply.Format(target, new string('x', 4000)).Length > 4000, "answer length boundary");
            bool Reject(ReplyTarget candidate, string text)
            {
                try { QuestionReply.Format(candidate, text); return false; }
                catch (ArgumentException) { return true; }
            }
            foreach (var text in new[] { "", " \t\n", new string('x', 4001), "a\0b", "\ud800" })
                expect(Reject(target, text), "invalid answer rejected");
            foreach (var bad in new[] { target with { ThreadId = "local:example" }, target with { Key = "other" },
                target with { CallId = "call_another" }, target with { Index = 0 }, target with { At = default } })
                expect(Reject(bad, "ok"), "unbound target rejected");

            File.WriteAllText(alternate, "unrelated\n");
            File.SetLastWriteTimeUtc(alternate, File.GetLastWriteTimeUtc(log).AddMinutes(1));
            expect(Find(item) == null, "a newer unrelated rollout does not fall back to a stale file");
            File.Delete(alternate);
            File.WriteAllText(log, logText.Replace("Which", "Other"));
            expect(Find(item) == null, "matching offset and call ID cannot authorize a changed preview");
            File.WriteAllText(log, logText + "{");
            expect(Find(item) == null, "an unfinished append blocks replies");
            File.WriteAllText(log, logText + Line(new { type = "function_call_output", call_id = Call,
                output = """{"accepted":false}""" }));
            expect(Find(item) == null, "newly cancelled delivery invalidates the target");
            File.WriteAllText(log, logText + new string('x', 4 * 1024 * 1024 + 33) + "\n");
            expect(Find(item) == null, "incomplete tracker catch-up blocks replies");
            File.WriteAllText(log, logText + Line(new { type = "message", role = "user",
                content = new[] { new { type = "input_text", text = message } } }));
            expect(Find(item) == null && Find(Item(0)) != null, "a fresh answer resolves only its own question");
            expect(original.SequenceEqual(File.ReadAllBytes(checkpoint)), "reply lookup never writes the checkpoint");
            File.WriteAllText(checkpoint, "{");
            expect(Find(Item(0)) == null && File.ReadAllText(checkpoint) == "{", "damaged checkpoint fails closed");
        }
        finally
        {
            foreach (string file in new[] { log, alternate, checkpoint }) File.Delete(file);
            Directory.Delete(sessions);
            Directory.Delete(home);
            Directory.Delete(root);
        }
    }
}
